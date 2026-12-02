using System.Globalization;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Modules.Certificates.Shared;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Certificates.Pdf;

internal sealed class CertificatePdfModelProvider(CertificatesModuleDbContext dbContext) : IPdfModelProvider<CertificateModel>
{
    public string TemplateKey => "certificate";

    public async Task<ErrorOr<CertificateModel>> GetModelAsync(PdfModelRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.OwnerType != "certificate" || !Guid.TryParse(request.OwnerId, out var id) ||
            request.IdempotencyKey != $"certificate:{id}")
            return CertificateErrors.NotFound;

        // The immutable creation snapshot is scoped by the references emitted in our Outbox.
        // Background generation has no HTTP caller; never depend on ICurrentUser here.
        var snapshot = await dbContext.Certificates.AsNoTracking()
            .IgnoreQueryFilters(["UserIsolation"])
            .Where(c => c.Id == id)
            .Select(c => new { c.RecipientName, c.Title, c.CreatedAt })
            .SingleOrDefaultAsync(ct);
        if (snapshot is null) return CertificateErrors.NotFound;

        return new CertificateModel(snapshot.RecipientName, snapshot.Title,
            snapshot.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}
