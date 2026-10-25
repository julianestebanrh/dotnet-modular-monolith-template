using ErrorOr;

namespace ModularMonolith.Modules.Certificates.Shared;

internal static class CertificateErrors
{
    public static Error NotFound => Error.NotFound("Certificates.NotFound", "Certificate not found.");
}
