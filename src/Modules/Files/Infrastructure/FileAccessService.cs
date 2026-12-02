using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Domain.ValueObjects;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Files.Infrastructure;

internal sealed partial class FileAccessService(
    FilesModuleDbContext dbContext,
    IFileStorage storage,
    IConfiguration configuration,
    ILogger<FileAccessService> logger) : IFileAccess
{
    public async Task<ErrorOr<FileMetadata>> GetMetadataAsync(string ownerModule, Guid fileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!ValidOwner(ownerModule) || fileId == Guid.Empty) return NotFound();
        var id = FileId.From(fileId);
        var metadata = await ProjectMetadata(OwnedFiles(ownerModule).Where(file => file.Id == id)).SingleOrDefaultAsync(ct);
        return metadata is null ? NotFound() : metadata;
    }

    public async Task<ErrorOr<FileMetadata>> FindByIdempotencyKeyAsync(string ownerModule, string idempotencyKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!ValidOwner(ownerModule)) return NotFound();
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
            return Error.Validation("files.invalid_idempotency_key", "An idempotency key of at most 200 characters is required.");
        var metadata = await ProjectMetadata(OwnedFiles(ownerModule).Where(file => file.IdempotencyKey == idempotencyKey))
            .SingleOrDefaultAsync(ct);
        return metadata is null ? NotFound() : metadata;
    }

    public async Task<ErrorOr<Stream>> OpenReadAsync(string ownerModule, Guid fileId, CancellationToken ct = default)
    {
        var result = await FindReadyAsync(ownerModule, fileId, ct);
        if (result.IsError) return result.Errors;
        var file = result.Value;
        try
        {
            var stream = await storage.OpenReadAsync(file.StorageKey!, ct);
            return stream is null ? StorageUnavailable(file) : stream;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        // This boundary deliberately discards provider exceptions: even exception messages can
        // contain keys, filesystem paths or bearer URLs. Only persisted identifiers are logged.
        catch (Exception) { return StorageUnavailable(file); }
    }

    public async Task<ErrorOr<Uri?>> GetTemporaryUrlAsync(string ownerModule, Guid fileId, TimeSpan lifetime, CancellationToken ct = default)
    {
        var result = await FindReadyAsync(ownerModule, fileId, ct);
        if (result.IsError) return result.Errors;
        var file = result.Value;
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromDays(7)) return InvalidLifetime();
        try
        {
            // Providers do not check existence when signing; do not hand out a URL (or Local's
            // null fallback) for a Ready record whose object has disappeared.
            if (!await storage.ExistsAsync(file.StorageKey!, ct)) return StorageUnavailable(file);
            return await storage.GetTemporaryUrlAsync(file.StorageKey!, lifetime, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (FileStorageException ex) when (ex.Failure == FileStorageFailure.InvalidLifetime) { return InvalidLifetime(); }
        catch (Exception) { return StorageUnavailable(file); }
    }

    private IQueryable<FileRecord> OwnedFiles(string ownerModule) =>
        dbContext.FileRecords.AsNoTracking().Where(file => file.OwnerModule == ownerModule);

    private static IQueryable<FileMetadata> ProjectMetadata(IQueryable<FileRecord> files) =>
        files.Select(file => new FileMetadata(file.Id.Value, file.OwnerType, file.OwnerId,
            file.ContentType ?? string.Empty, file.Size, file.Sha256, MapStatus(file.Status),
            file.TemplateKey, file.TemplateVersion, file.CreatedAt, file.UpdatedAt));

    private async Task<ErrorOr<StorageReference>> FindReadyAsync(string ownerModule, Guid fileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!ValidOwner(ownerModule) || fileId == Guid.Empty) return NotFound();
        var id = FileId.From(fileId);
        var file = await OwnedFiles(ownerModule).Where(file => file.Id == id)
            .Select(file => new StorageReference(file.Id.Value, file.OwnerModule, file.StorageProvider, file.StorageKey, file.Status))
            .SingleOrDefaultAsync(ct);
        if (file is null) return NotFound();
        if (file.Status != FileStatus.Ready) return Error.Conflict("files.not_ready", "File is not ready.");
        // IFileStorage is a single configured backend, not a provider router. Never read a key
        // from a different backend after configuration changes; migration is an explicit operation.
        if (file.StorageKey is null || file.StorageProvider is null ||
            !string.Equals(file.StorageProvider, configuration["Storage:Provider"], StringComparison.Ordinal))
            return StorageUnavailable(file);
        return file;
    }

    private static FileAccessStatus MapStatus(FileStatus status) => status switch
    {
        FileStatus.Pending => FileAccessStatus.Pending,
        FileStatus.Processing => FileAccessStatus.Processing,
        FileStatus.Ready => FileAccessStatus.Ready,
        FileStatus.Failed => FileAccessStatus.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(status), "Unsupported file status.")
    };

    private Error StorageUnavailable(StorageReference file)
    {
        LogStorageUnavailable(logger, file.Id, file.OwnerModule);
        return Error.Failure("files.storage_unavailable", "File storage is unavailable.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "File storage unavailable for file {FileId} owned by module {OwnerModule}")]
    private static partial void LogStorageUnavailable(ILogger logger, Guid fileId, string ownerModule);

    private static bool ValidOwner(string? ownerModule) => !string.IsNullOrWhiteSpace(ownerModule) && ownerModule.Length <= 100;
    private static Error NotFound() => Error.NotFound("files.not_found", "File not found.");
    private static Error InvalidLifetime() => Error.Validation("files.invalid_lifetime", "URL lifetime must be positive and at most seven days.");

    private sealed record StorageReference(Guid Id, string OwnerModule, string? StorageProvider, string? StorageKey, FileStatus Status);
}
