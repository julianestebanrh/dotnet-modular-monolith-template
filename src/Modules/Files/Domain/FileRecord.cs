using ErrorOr;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Domain.ValueObjects;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Files.Domain;

/// <summary>
/// File metadata only; authorization and owner-specific data stay in the owning module.
/// OwnerId is an opaque string (max 128) so owners can use Guid, numeric or external identifiers.
/// Audit timestamps are assigned at save time by BaseModuleDbContext. Transitions also record
/// the supplied UTC time in UpdatedAt. PostgreSQL's xmin system column is mapped as a shadow
/// row-version concurrency token: competing claims fail with DbUpdateConcurrencyException
/// at save time. No application-managed column or schema migration is needed for xmin.
/// Processing leases allow abandoned reservations to be reclaimed; callers handle a lost claim.
/// </summary>
public sealed class FileRecord : Entity<FileId>, IAuditable
{
    // Only these public messages may be persisted, never exception messages, paths or PII.
    public const string GenerationFailed = "File generation failed.";
    public const string StorageFailed = "File storage failed.";
    public const string TemplateFailed = "File template failed.";
    public const string TemplateNotFound = "File template not found.";
    public const string ModelUnavailable = "File model unavailable.";
    public const string RenderRejected = "File render rejected.";
    public const string PdfServiceUnavailable = "PDF service unavailable.";
    public const string GenerationTimedOut = "File generation timed out.";

    /// <summary>Maps failure categories to the public whitelist; unknown categories fail generically.</summary>
    public static string SafeErrorFor(FileFailureCategory category) => category switch
    {
        FileFailureCategory.StorageFailed => StorageFailed,
        FileFailureCategory.TemplateFailed => TemplateFailed,
        FileFailureCategory.TemplateNotFound => TemplateNotFound,
        FileFailureCategory.ModelUnavailable => ModelUnavailable,
        FileFailureCategory.RenderRejected => RenderRejected,
        FileFailureCategory.PdfServiceUnavailable => PdfServiceUnavailable,
        FileFailureCategory.GenerationTimedOut => GenerationTimedOut,
        _ => GenerationFailed
    };

    public string OwnerModule { get; private set; } = string.Empty;
    public string OwnerType { get; private set; } = string.Empty;
    public string OwnerId { get; private set; } = string.Empty;
    public string? StorageProvider { get; private set; }
    public string? StorageKey { get; private set; }
    public string? ContentType { get; private set; }
    public long Size { get; private set; }
    public string? Sha256 { get; private set; }
    public string? TemplateKey { get; private set; }
    public string? TemplateVersion { get; private set; }
    public FileStatus Status { get; private set; }
    public string? SafeError { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    private FileRecord() { } // EF materialization

    public static ErrorOr<FileRecord> Request(
        string ownerModule, string ownerType, string ownerId, string idempotencyKey,
        string? templateKey = null, string? templateVersion = null)
    {
        if (!IsRequired(ownerModule, 100) || !IsRequired(ownerType, 100) ||
            !IsRequired(ownerId, 128) || !IsRequired(idempotencyKey, 200))
            return Error.Validation("Files.InvalidOwner", "Owner and idempotency fields are required and must fit their limits.");

        // The requested key must survive enqueue without serializing owner/model data into Hangfire.
        // A null version means generation has not yet successfully used a template version.
        if ((templateKey is not null && !IsRequired(templateKey, 200)) ||
            (templateVersion is not null && (!IsRequired(templateKey, 200) || !IsRequired(templateVersion, 100))))
            return Error.Validation("Files.InvalidTemplate", "Template fields must fit their limits; a version requires a key.");

        return new FileRecord
        {
            Id = FileId.New(),
            OwnerModule = ownerModule,
            OwnerType = ownerType,
            OwnerId = ownerId,
            IdempotencyKey = idempotencyKey,
            TemplateKey = templateKey,
            TemplateVersion = templateVersion,
            Status = FileStatus.Pending
        };
    }

    /// <summary>Records the version used by a successful generation, never a speculative lookup.</summary>
    public ErrorOr<Success> RecordTemplateVersion(int version)
    {
        if (Status != FileStatus.Processing) return InvalidTransition();
        if (!IsRequired(TemplateKey, 200) || version < 1)
            return Error.Validation("Files.InvalidTemplate", "A template key and a positive version are required.");
        TemplateVersion = version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Result.Success;
    }

    /// <summary>Claims pending/failed work, or reclaims processing work at or beyond its lease expiry.</summary>
    public ErrorOr<Success> StartProcessing(DateTime utcNow, TimeSpan lease)
    {
        if (Status == FileStatus.Ready) return InvalidTransition();
        if (lease <= TimeSpan.Zero)
            return Error.Validation("Files.InvalidLease", "A positive processing lease is required.");
        if (Status is not (FileStatus.Pending or FileStatus.Failed) &&
            !(Status == FileStatus.Processing && utcNow - UpdatedAt >= lease)) return InvalidTransition();
        Status = FileStatus.Processing;
        SafeError = null;
        UpdatedAt = utcNow;
        return Result.Success;
    }

    /// <summary>Reclaims a ready file only when the caller has established that its stored object is missing.</summary>
    public ErrorOr<Success> Regenerate(DateTime utcNow)
    {
        if (Status != FileStatus.Ready) return InvalidTransition();
        StorageProvider = null;
        StorageKey = null;
        ContentType = null;
        Size = 0;
        Sha256 = null;
        SafeError = null;
        Status = FileStatus.Processing;
        UpdatedAt = utcNow;
        return Result.Success;
    }

    public ErrorOr<Success> MarkReady(
        string storageProvider, string storageKey, string contentType, long size, string sha256, DateTime utcNow)
    {
        if (Status != FileStatus.Processing) return InvalidTransition();
        if (!IsRequired(storageProvider, 100) || !IsRequired(storageKey, 1024) ||
            !IsRequired(contentType, 200) || size < 0 || sha256 is null ||
            sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
            return Error.Validation("Files.InvalidStorageMetadata", "Valid storage metadata, non-negative size and a 64-digit SHA-256 hex digest are required.");

        StorageProvider = storageProvider;
        StorageKey = storageKey;
        ContentType = contentType;
        Size = size;
        Sha256 = sha256;
        SafeError = null;
        Status = FileStatus.Ready;
        UpdatedAt = utcNow;
        return Result.Success;
    }

    /// <summary>
    /// Accepts only the public failure constants (max 500 characters); SafeErrorFor maps categories to them.
    /// Callers classify failures; raw exception text must never be passed through to persistence.
    /// </summary>
    public ErrorOr<Success> MarkFailed(string safeError, DateTime utcNow)
    {
        if (Status != FileStatus.Processing) return InvalidTransition();
        if (!IsRequired(safeError, 500) || safeError is not (GenerationFailed or StorageFailed or TemplateFailed or
            TemplateNotFound or ModelUnavailable or RenderRejected or PdfServiceUnavailable or GenerationTimedOut))
            return Error.Validation("Files.InvalidSafeError", "A supported public file failure message is required (maximum 500 characters).");

        SafeError = safeError;
        Status = FileStatus.Failed;
        UpdatedAt = utcNow;
        return Result.Success;
    }

    private static bool IsRequired(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;

    private static Error InvalidTransition() =>
        Error.Conflict("Files.InvalidTransition", "The file cannot perform this transition in its current state.");
}
