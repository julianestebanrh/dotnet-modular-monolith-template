using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Modules.Certificates.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler.
[InboxHandlerKey("certificates.file-generation-failed.handler")]
public sealed class FileGenerationFailedEventHandler(
    CertificatesModuleDbContext dbContext,
    TimeProvider clock) : IEventHandler<FileGenerationFailedEvent>
#pragma warning restore CA1711
{
    public async Task HandleAsync(FileGenerationFailedEvent domainEvent, CancellationToken ct)
    {
        if (domainEvent.OwnerModule != "certificates" || domainEvent.OwnerType != "certificate" ||
            !Guid.TryParse(domainEvent.OwnerId, out var certificateId)) return;

        var certificate = await dbContext.Certificates
            .IgnoreQueryFilters(["UserIsolation"])
            .SingleOrDefaultAsync(c => c.Id == certificateId, ct);
        if (certificate is null || certificate.Status != CertificateStatus.Requested) return;

        if (certificate.MarkFailed(clock.GetUtcNow().UtcDateTime).IsError) return;
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent delivery already moved this certificate out of Requested; nothing here committed.
        }
    }
}
