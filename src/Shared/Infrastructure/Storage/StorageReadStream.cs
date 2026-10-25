using Amazon.Runtime;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Storage;

/// <summary>Owns provider response resources and sanitizes deferred read failures too.</summary>
internal sealed class StorageReadStream(Stream inner, bool s3, IDisposable? response = null) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => Safe(() => inner.Length);
    public override long Position { get => Safe(() => inner.Position); set => Safe(() => inner.Position = value); }
    public override int Read(byte[] buffer, int offset, int count) => Safe(() => inner.Read(buffer, offset, count));
    public override int Read(Span<byte> buffer)
    {
        try { return inner.Read(buffer); }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try { return await inner.ReadAsync(buffer, cancellationToken); }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override long Seek(long offset, SeekOrigin origin) => Safe(() => inner.Seek(offset, origin));
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        try { if (disposing) { inner.Dispose(); response?.Dispose(); } }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
        finally { base.Dispose(disposing); }
    }

    private T Safe<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }
    private static bool IsProviderFailure(Exception ex) => ex is IOException or AmazonServiceException or AmazonClientException or HttpRequestException;
    private FileStorageException Failure() => new(FileStorageFailure.ProviderFailure, s3);
}
