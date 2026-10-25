using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Modules.Certificates.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Certificates.Features.GetCertificate;

internal sealed class GetCertificateQueryHandler(CertificatesModuleDbContext dbContext, ICurrentUser currentUser)
    : IQueryHandler<GetCertificateQuery, GetCertificateResponse>
{
    public async Task<ErrorOr<GetCertificateResponse>> Handle(GetCertificateQuery query, CancellationToken ct)
    {
        var certificate = await dbContext.Certificates.AsNoTracking()
            .Where(c => c.Id == query.CertificateId && c.UserId == currentUser.UserId)
            .Select(c => new GetCertificateResponse(c.Id, c.Status.ToString(), c.Title, c.RecipientName, c.CreatedAt))
            .SingleOrDefaultAsync(ct);

        return certificate is null ? CertificateErrors.NotFound : certificate;
    }
}
