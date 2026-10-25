using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Certificates.Features.DownloadCertificate;

public sealed record DownloadCertificateQuery(Guid CertificateId) : IQuery<Stream>;
