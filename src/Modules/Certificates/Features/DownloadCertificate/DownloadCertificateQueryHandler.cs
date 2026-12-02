using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Modules.Certificates.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Certificates.Features.DownloadCertificate;

internal sealed class DownloadCertificateQueryHandler(
    CertificatesModuleDbContext dbContext,
    ICurrentUser currentUser,
    IFileAccess fileAccess) : IQueryHandler<DownloadCertificateQuery, Stream>
{
    public async Task<ErrorOr<Stream>> Handle(DownloadCertificateQuery query, CancellationToken ct)
    {
        var certificate = await dbContext.Certificates.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == query.CertificateId && c.UserId == currentUser.UserId, ct);
        if (certificate is null) return CertificateErrors.NotFound;
        if (certificate.Status != CertificateStatus.Ready || certificate.FileId is null)
            return CertificateErrors.NotReady;

        // Business ownership is checked before the read port, including for unknown ids.
        try
        {
            var file = await fileAccess.OpenReadAsync("certificates", certificate.FileId.Value, ct);
            return file.IsError ? CertificateErrors.FileUnavailable : file.Value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Never expose storage details, owner information or exception text.
            return CertificateErrors.FileUnavailable;
        }
    }
}
