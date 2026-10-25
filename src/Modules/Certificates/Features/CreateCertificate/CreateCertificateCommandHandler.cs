using ErrorOr;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Certificates.Features.CreateCertificate;

internal sealed class CreateCertificateCommandHandler(
    CertificatesModuleDbContext dbContext,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<CreateCertificateCommand, CreateCertificateResponse>
{
    public async Task<ErrorOr<CreateCertificateResponse>> Handle(CreateCertificateCommand command, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var result = Certificate.Request(currentUser.UserId, command.RecipientName, command.Title, currentUser.Email);
        if (result.IsError) return result.Errors;

        var certificate = result.Value;
        dbContext.Certificates.Add(certificate);
        var request = new FileGenerationRequestedEvent("certificates", "certificate", certificate.Id.ToString(),
            "certificate", $"certificate:{certificate.Id}");
        dbContext.OutboxMessages.Add(OutboxMessage.Create(request, utcNow));
        await dbContext.SaveChangesAsync(ct);

        return new CreateCertificateResponse(certificate.Id);
    }
}
