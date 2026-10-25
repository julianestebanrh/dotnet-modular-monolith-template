using ErrorOr;

namespace ModularMonolith.Modules.Certificates.Shared;

internal static class CertificateErrors
{
    public static Error NotFound => Error.NotFound("Certificates.NotFound", "Certificate not found.");
    public static Error NotReady => Error.Conflict("Certificates.NotReady", "Certificate is not ready.");
    public static Error FileUnavailable => Error.Failure("Certificates.FileUnavailable", "Certificate download is unavailable.");
}
