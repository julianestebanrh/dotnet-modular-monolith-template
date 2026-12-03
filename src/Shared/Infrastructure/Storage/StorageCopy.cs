using System.Buffers;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Storage;

internal static class StorageCopy
{
    public static void CheckLength(Stream content, long limit, bool s3)
    {
        if (content.CanSeek && content.Length > limit)
            throw new FileStorageException(FileStorageFailure.SizeLimitExceeded, s3);
    }

    public static async Task CopyAsync(Stream source, Stream destination, long limit, bool s3, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                if (read > limit - total) throw new FileStorageException(FileStorageFailure.SizeLimitExceeded, s3);
                total += read;
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    public static void ValidateLifetime(TimeSpan lifetime, bool s3)
    {
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromDays(7))
            throw new FileStorageException(FileStorageFailure.InvalidLifetime, s3);
    }
}
