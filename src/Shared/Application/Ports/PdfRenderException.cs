namespace ModularMonolith.Shared.Application.Ports;

/// <summary>Category-only failure. Deliberately excludes original exceptions and provider content.</summary>
public sealed class PdfRenderException : Exception
{
    public PdfRenderException(PdfRenderFailure failure) : base($"PDF rendering failed: {SafeCategory(failure)}.")
    {
        Failure = failure;
    }

    public PdfRenderFailure Failure { get; }

    private static string SafeCategory(PdfRenderFailure failure) => failure switch
    {
        PdfRenderFailure.InvalidRequest => nameof(PdfRenderFailure.InvalidRequest),
        PdfRenderFailure.TooLarge => nameof(PdfRenderFailure.TooLarge),
        PdfRenderFailure.Timeout => nameof(PdfRenderFailure.Timeout),
        PdfRenderFailure.ServiceUnavailable => nameof(PdfRenderFailure.ServiceUnavailable),
        _ => nameof(PdfRenderFailure.Rejected)
    };
}

public enum PdfRenderFailure
{
    InvalidRequest,
    TooLarge,
    Timeout,
    ServiceUnavailable,
    Rejected
}
