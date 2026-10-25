using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Certificates.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler.
[InboxHandlerKey("certificates.file-ready.handler")]
public sealed class FileReadyEventHandler(
    CertificatesModuleDbContext dbContext,
    IConfiguration configuration,
    TimeProvider clock) : IEventHandler<FileReadyEvent>
#pragma warning restore CA1711
{
    public async Task HandleAsync(FileReadyEvent domainEvent, CancellationToken ct)
    {
        if (domainEvent.OwnerModule != "certificates" || domainEvent.OwnerType != "certificate" ||
            !Guid.TryParse(domainEvent.OwnerId, out var certificateId)) return;

        var certificate = await dbContext.Certificates
            .IgnoreQueryFilters(["UserIsolation"])
            .SingleOrDefaultAsync(c => c.Id == certificateId, ct);
        if (certificate is null || certificate.Status != CertificateStatus.Requested) return;

        var now = clock.GetUtcNow().UtcDateTime;
        if (certificate.MarkReady(domainEvent.FileId, now).IsError) return;

        // Identity's AppSettings type is module-private. Read the same host-owned configuration
        // without introducing a module reference; host startup validates the base URL.
        var downloadUrl = $"{configuration["AppSettings:BaseUrl"]!.TrimEnd('/')}/api/v1/certificates/{certificate.Id}/download";
        var email = new DocumentEmailRequestedEvent("certificates", certificate.RequesterEmail,
            certificate.RecipientName, "Your certificate is ready", "Your certificate is ready to download.",
            [new EmailFileReference(domainEvent.FileId, "certificate.pdf")], downloadUrl);
        dbContext.Enqueue(email, now);
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent delivery completed this certificate first and queued its own email; nothing here committed.
        }
    }
}
