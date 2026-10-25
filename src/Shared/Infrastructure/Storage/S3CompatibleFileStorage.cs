using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Storage;

internal sealed class S3CompatibleFileStorage(
    IAmazonS3 client, IOptions<FileStorageOptions> options, TimeProvider timeProvider) : IFileStorage
{
    private readonly FileStorageOptions _options = options.Value;

    public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var fullKey = StorageKey.WithPrefix(key, _options);
            StorageCopy.CheckLength(content, _options.MaxFileSizeBytes, true);
            // Bound and fully stage the input before PUT. In particular, non-seekable uploads must
            // never publish an oversized object, replace a valid object, or leave a multipart upload.
            using var staged = new MemoryStream();
            await StorageCopy.CopyAsync(content, staged, _options.MaxFileSizeBytes, true, ct);
            staged.Position = 0;
            await client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _options.S3.Bucket, Key = fullKey, InputStream = staged,
                ContentType = contentType, AutoCloseStream = false
            }, ct);
        }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        try
        {
            var fullKey = StorageKey.WithPrefix(key, _options);
            var response = await client.GetObjectAsync(new GetObjectRequest { BucketName = _options.S3.Bucket, Key = fullKey }, ct);
            return new StorageReadStream(response.ResponseStream, true, response);
        }
        catch (AmazonS3Exception ex) when (IsMissing(ex)) { return null; }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        try
        {
            var fullKey = StorageKey.WithPrefix(key, _options);
            await client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = _options.S3.Bucket, Key = fullKey }, ct);
            return true;
        }
        catch (AmazonS3Exception ex) when (IsMissing(ex)) { return false; }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        try
        {
            var fullKey = StorageKey.WithPrefix(key, _options);
            // S3 DELETE returns success even for missing keys. HEAD supplies the port's existed flag.
            // As with ordinary filesystem deletion, this observation is not a cross-writer lock.
            if (!await ExistsAsync(key, ct)) return false;
            await client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _options.S3.Bucket, Key = fullKey }, ct);
            return true;
        }
        catch (AmazonS3Exception ex) when (IsMissing(ex)) { return false; }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    public async Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var fullKey = StorageKey.WithPrefix(key, _options);
            StorageCopy.ValidateLifetime(lifetime, true);
            var protocol = _options.S3.ServiceUrl is not null && new Uri(_options.S3.ServiceUrl).Scheme == "http"
                ? Protocol.HTTP : Protocol.HTTPS;
            return new Uri(await client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
            {
                BucketName = _options.S3.Bucket, Key = fullKey, Verb = HttpVerb.GET,
                Expires = timeProvider.GetUtcNow().UtcDateTime.Add(lifetime), Protocol = protocol
            }));
        }
        catch (Exception ex) when (IsProviderFailure(ex)) { throw Failure(); }
    }

    private static bool IsMissing(AmazonS3Exception ex) => ex.StatusCode == HttpStatusCode.NotFound
        && ex.ErrorCode is not ("NoSuchBucket" or "AccessDenied");
    private static bool IsProviderFailure(Exception ex) => ex is AmazonServiceException or AmazonClientException or IOException or HttpRequestException or ArgumentException;
    private static FileStorageException Failure() => new(FileStorageFailure.ProviderFailure, true);
}
