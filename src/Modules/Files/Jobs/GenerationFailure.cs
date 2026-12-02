using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Files.Jobs;

/// <summary>Only categories and whitelist messages cross the job failure boundary, never exception payloads.</summary>
internal sealed record GenerationFailure(bool IsPermanent, FileFailureCategory Category)
{
    public string SafeMessage => FileRecord.SafeErrorFor(Category);

    public static GenerationFailure Classify(Exception error) => error switch
    {
        TemplateRenderException => new(true, FileFailureCategory.TemplateFailed),
        PdfRenderException { Failure: PdfRenderFailure.InvalidRequest or PdfRenderFailure.Rejected } =>
            new(true, FileFailureCategory.RenderRejected),
        PdfRenderException { Failure: PdfRenderFailure.TooLarge } => new(true, FileFailureCategory.GenerationFailed),
        PdfRenderException { Failure: PdfRenderFailure.Timeout } => new(false, FileFailureCategory.GenerationTimedOut),
        PdfRenderException { Failure: PdfRenderFailure.ServiceUnavailable } => new(false, FileFailureCategory.PdfServiceUnavailable),
        FileStorageException storage => new(storage.Failure == FileStorageFailure.SizeLimitExceeded, FileFailureCategory.StorageFailed),
        _ => new(false, FileFailureCategory.GenerationFailed)
    };

    // Three total generation attempts: the initial execution (0) and retries 1 and 2.
    // Keep the terminal boundary explicit even though Hangfire's retry filter permits three retries.
    public static bool IsFinalAttempt(int retryCount) => retryCount >= 2;
}

/// <summary>Safe exception persisted/logged by Hangfire. No inner exception can carry HTML, model data or paths.</summary>
internal sealed class FileGenerationRetryException(string safeMessage) : Exception(safeMessage);
