namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Stores bytes under opaque, case-sensitive, forward-slash-separated keys. Keys must be non-empty,
/// relative, at most 1024 UTF-8 bytes, and contain no empty, dot, traversal, backslash or control-character
/// segments (including encoded traversal/separators). Spaces, plus signs and Unicode are supported.
/// Authorization, retention and business metadata belong to callers, not this port.
/// </summary>
public interface IFileStorage
{
    /// <summary>
    /// Saves from the current stream position, replacing any existing object atomically. Does not dispose
    /// the caller's stream. The configured size limit defaults to 25 MB; oversized seekable streams are
    /// rejected by Length up front, and other streams are counted before publication.
    /// </summary>
    /// <exception cref="FileStorageException">Invalid key, size limit exceeded, or provider failure.</exception>
    Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default);

    /// <summary>Opens a read-only stream owned by the caller, or returns null when the key is missing.</summary>
    /// <exception cref="FileStorageException">Invalid key or provider failure.</exception>
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default);

    /// <summary>Deletes an object, returning true if it existed. Repeated deletion returns false.</summary>
    /// <exception cref="FileStorageException">Invalid key or provider failure.</exception>
    Task<bool> DeleteAsync(string key, CancellationToken ct = default);

    /// <summary>Returns whether the object exists.</summary>
    /// <exception cref="FileStorageException">Invalid key or provider failure.</exception>
    Task<bool> ExistsAsync(string key, CancellationToken ct = default);

    /// <summary>
    /// Issues a bearer URL for a positive lifetime of at most seven days. Returns null for providers
    /// without this capability (Local). Does not check existence or set Content-Disposition.
    /// Treat the URL as a credential; never log it. Cancellation propagates as OperationCanceledException.
    /// </summary>
    /// <exception cref="FileStorageException">Invalid key/lifetime or provider failure.</exception>
    Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken ct = default);
}
