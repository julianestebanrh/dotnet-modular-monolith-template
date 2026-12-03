using ErrorOr;

namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Read-only access to Files. The owning module MUST authorize the caller before invoking this port;
/// ownerModule is an additional, case-sensitive ownership check, not user authorization.
/// Missing files and owner mismatches both return NotFound (files.not_found).
/// Cancellation propagates as OperationCanceledException. No storage keys, providers or failure details
/// are exposed. Metadata is a snapshot; callers must not assume it guarantees subsequent availability.
/// </summary>
public interface IFileAccess
{
    Task<ErrorOr<FileMetadata>> GetMetadataAsync(string ownerModule, Guid fileId, CancellationToken ct = default);

    /// <summary>Looks up an exact, owner-scoped key. Blank/oversized keys return Validation (files.invalid_idempotency_key).</summary>
    Task<ErrorOr<FileMetadata>> FindByIdempotencyKeyAsync(string ownerModule, string idempotencyKey, CancellationToken ct = default);

    /// <summary>
    /// Opens a stream owned and disposed by the caller. Non-Ready files return Conflict (files.not_ready).
    /// Missing objects, provider mismatches and storage failures return Failure (files.storage_unavailable).
    /// </summary>
    Task<ErrorOr<Stream>> OpenReadAsync(string ownerModule, Guid fileId, CancellationToken ct = default);

    /// <summary>
    /// Requires Ready status and an existing storage object, with the same errors as OpenReadAsync.
    /// Returns success with null when the provider cannot issue URLs (Local); the owner must then stream
    /// through OpenReadAsync. A positive lifetime of at most seven days is required, otherwise Validation
    /// (files.invalid_lifetime). Treat returned URLs as bearer credentials: never log them.
    /// </summary>
    Task<ErrorOr<Uri?>> GetTemporaryUrlAsync(string ownerModule, Guid fileId, TimeSpan lifetime, CancellationToken ct = default);
}
