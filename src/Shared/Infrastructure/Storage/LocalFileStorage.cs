using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Storage;

internal sealed class LocalFileStorage : IFileStorage
{
    private readonly FileStorageOptions _options;
    private readonly string _root;
    private readonly string _rootBoundary;

    public LocalFileStorage(IOptions<FileStorageOptions> options)
    {
        _options = options.Value;
        _root = Path.GetFullPath(_options.Local.RootPath, AppContext.BaseDirectory);
        _rootBoundary = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
    }

    public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = Resolve(key);
            StorageCopy.CheckLength(content, _options.MaxFileSizeBytes, false);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            CheckNoLinks(path);
            var temporary = Path.Combine(directory, ".storage-" + Guid.NewGuid().ToString("N"));
            try
            {
                await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    81920, FileOptions.Asynchronous))
                {
                    await StorageCopy.CopyAsync(content, target, _options.MaxFileSizeBytes, false, ct);
                    await target.FlushAsync(ct);
                }
                ct.ThrowIfCancellationRequested();
                CheckNoLinks(path);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = Resolve(key);
            return await Task.FromResult<Stream?>(new StorageReadStream(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan), false));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = Resolve(key);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return await Task.FromResult(true);
        }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = Resolve(key);
            return await Task.FromResult(File.Exists(path));
        }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _ = StorageKey.WithPrefix(key, _options);
        StorageCopy.ValidateLifetime(lifetime, false);
        return Task.FromResult<Uri?>(null);
    }

    private string Resolve(string key)
    {
        var fullKey = StorageKey.WithPrefix(key, _options);
        var path = Path.GetFullPath(Path.Combine(_root, fullKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_rootBoundary, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new FileStorageException(FileStorageFailure.InvalidKey, false);
        CheckNoLinks(path);
        return path;
    }

    private void CheckNoLinks(string path)
    {
        // Reject all reparse points, not just links known to lead outside. The host owns the root and
        // its ancestors; path checks cannot prevent a hostile concurrent filesystem writer's TOCTOU race.
        var current = _root;
        RejectLink(current);
        foreach (var segment in Path.GetRelativePath(_root, path).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            RejectLink(current);
        }
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Failure();
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static bool IsProviderFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
    private static FileStorageException Failure() => new(FileStorageFailure.ProviderFailure, false);
}
