using ErrorOr;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Domain.ValueObjects;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Files.Domain;

/// <summary>
/// File metadata only; authorization and owner-specific data stay in the owning module.
/// OwnerId is an opaque string (max 128) so owners can use Guid, numeric or external identifiers.
/// Audit timestamps are assigned at save time by BaseModuleDbContext. Transitions also record
/// the supplied UTC time in UpdatedAt. As with Example, there is no concurrency token;
/// generation jobs must coordinate competing workers and idempotent retries.
/// </summary>
public sealed class FileRecord : Entity<FileId>, IAuditable
{
    // Only these public messages may be persisted, never exception messages, paths or PII.
    public const string GenerationFailed = "File generation failed.";
    public const string StorageFailed = "File storage failed.";
    public const string TemplateFailed = "File template failed.";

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

        if ((templateKey is not null || templateVersion is not null) &&
            (!IsRequired(templateKey, 200) || !IsRequired(templateVersion, 100)))
            return Error.Validation("Files.InvalidTemplate", "Template key and version must both be supplied and fit their limits.");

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

    public ErrorOr<Success> StartProcessing(DateTime utcNow)
    {
        if (Status is not (FileStatus.Pending or FileStatus.Failed)) return InvalidTransition();
        Status = FileStatus.Processing;
        SafeError = null;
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
    /// Accepts only GenerationFailed, StorageFailed or TemplateFailed (max 500 characters).
    /// Callers classify failures; raw exception text must never be passed through to persistence.
    /// </summary>
    public ErrorOr<Success> MarkFailed(string safeError, DateTime utcNow)
    {
        if (Status != FileStatus.Processing) return InvalidTransition();
        if (!IsRequired(safeError, 500) || safeError is not (GenerationFailed or StorageFailed or TemplateFailed))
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
