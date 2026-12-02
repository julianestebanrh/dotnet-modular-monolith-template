using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Certificates.Features.GetCertificate;

public sealed record GetCertificateQuery(Guid CertificateId) : IQuery<GetCertificateResponse>;
