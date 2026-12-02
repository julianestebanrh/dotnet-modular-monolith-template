namespace ModularMonolith.Modules.Certificates.Features.GetCertificate;

public sealed record GetCertificateResponse(Guid CertificateId, string Status, string Title, string RecipientName, DateTime CreatedAt);
