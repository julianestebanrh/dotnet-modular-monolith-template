using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.IntegrationTests.Storage;

public sealed class StorageFixture : IAsyncLifetime
{
    private const string Image = "chrislusf/seaweedfs:4.48@sha256:4e61d15fd35994cb1e43e1e553dff106794841fd9a99ade2fc8c8bfce4d7872d";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "storage-contract-" + Guid.NewGuid().ToString("N"));
    private IContainer _container = null!;
    public string Endpoint { get; private set; } = null!;
    public string Root => Path.Combine(_directory, "local");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var configPath = Path.Combine(_directory, "s3.json");
        await File.WriteAllTextAsync(configPath,
            """{"identities":[{"name":"tests","credentials":[{"accessKey":"test-access","secretKey":"test-secret"}],"actions":["Admin","Read","Write","List","Tagging"]}]}""");
        _container = new ContainerBuilder(Image)
            .WithPortBinding(8333, true)
            .WithResourceMapping(FilePath.Of(configPath), DirectoryPath.Of("/etc/seaweedfs/"))
            .WithCommand("server", "-dir=/data", "-ip.bind=0.0.0.0", "-s3", "-s3.config=/etc/seaweedfs/s3.json")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8333).ForPath("/healthz")))
            .Build();
        await _container.StartAsync(); // A startup error is a real failure, never a skipped contract.
        Endpoint = $"http://{_container.Hostname}:{_container.GetMappedPublicPort(8333)}";
        using var client = new AmazonS3Client(new BasicAWSCredentials("test-access", "test-secret"), new AmazonS3Config
        {
            ServiceURL = Endpoint, ForcePathStyle = true, AuthenticationRegion = "us-east-1"
        });
        await client.PutBucketAsync(new PutBucketRequest { BucketName = "files" });
    }

    public ServiceProvider CreateProvider(bool s3, string prefix = "")
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = s3 ? "S3Compatible" : "Local",
            ["Storage:MaxFileSizeBytes"] = "16",
            ["Storage:KeyPrefix"] = prefix,
            ["Storage:Local:RootPath"] = Root,
            ["Storage:S3:ServiceUrl"] = Endpoint,
            ["Storage:S3:Region"] = "us-east-1",
            ["Storage:S3:Bucket"] = "files",
            ["Storage:S3:AccessKey"] = "test-access",
            ["Storage:S3:SecretKey"] = "test-secret"
        }).Build();
        var provider = new ServiceCollection().AddFileStorage(config).BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
        return provider;
    }

    public async Task DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}

#pragma warning disable CA1711 // xUnit collection naming convention.
[CollectionDefinition("Storage")]
public sealed class StorageCollection : ICollectionFixture<StorageFixture>;
#pragma warning restore CA1711

public abstract class FileStorageContractTests(StorageFixture fixture, bool s3)
{
    private static string Key => "contract/" + Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData("file")]
    [InlineData("nested/a + é 日本語.txt")]
    public async Task RoundTripOverwriteAndDelete(string suffix)
    {
        using var provider = fixture.CreateProvider(s3);
        var storage = provider.GetRequiredService<IFileStorage>();
        var key = Key + "/" + suffix;
        byte[] bytes = [0, 1, 2, 255];
        await storage.SaveAsync(key, new MemoryStream(bytes), "application/octet-stream");
        Assert.True(await storage.ExistsAsync(key));
        Assert.Equal(bytes, await Read(storage, key));
        await storage.SaveAsync(key, new MemoryStream([3, 4]), "application/octet-stream");
        Assert.Equal(new byte[] { 3, 4 }, await Read(storage, key));
        Assert.True(await storage.DeleteAsync(key));
        Assert.False(await storage.DeleteAsync(key));
        Assert.False(await storage.ExistsAsync(key));
        Assert.Null(await storage.OpenReadAsync(key));
    }

    [Fact]
    public async Task MissingObject()
    {
        using var provider = fixture.CreateProvider(s3);
        var storage = provider.GetRequiredService<IFileStorage>();
        var key = Key;
        Assert.Null(await storage.OpenReadAsync(key));
        Assert.False(await storage.ExistsAsync(key));
        Assert.False(await storage.DeleteAsync(key));
    }

    [Fact]
    public async Task PrefixesIsolateSameKey()
    {
        using var first = fixture.CreateProvider(s3, "first/" + Guid.NewGuid().ToString("N"));
        using var second = fixture.CreateProvider(s3, "second/" + Guid.NewGuid().ToString("N"));
        var a = first.GetRequiredService<IFileStorage>();
        var b = second.GetRequiredService<IFileStorage>();
        var key = Key;
        await a.SaveAsync(key, new MemoryStream([1]), "text/plain");
        Assert.False(await b.ExistsAsync(key));
        Assert.Null(await b.OpenReadAsync(key));
        Assert.False(await b.DeleteAsync(key));
        await b.SaveAsync(key, new MemoryStream([2]), "text/plain");
        Assert.Equal(new byte[] { 1 }, await Read(a, key));
        Assert.Equal(new byte[] { 2 }, await Read(b, key));
        Assert.True(await a.DeleteAsync(key));
        Assert.Equal(new byte[] { 2 }, await Read(b, key));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/../../x")]
    [InlineData("/absolute")]
    [InlineData("a\\b")]
    [InlineData("%2e%2e/x")]
    [InlineData("")]
    public async Task InvalidKeysCannotChangeStoredData(string bad)
    {
        using var provider = fixture.CreateProvider(s3);
        var storage = provider.GetRequiredService<IFileStorage>();
        var key = Key;
        await storage.SaveAsync(key, new MemoryStream([1]), "text/plain");
        await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(bad, new MemoryStream([2]), "text/plain"));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(bad));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.ExistsAsync(bad));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.DeleteAsync(bad));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.GetTemporaryUrlAsync(bad, TimeSpan.FromMinutes(1)));
        Assert.Equal(new byte[] { 1 }, await Read(storage, key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SizeLimitNeverPublishesOversizedData(bool seekable)
    {
        using var provider = fixture.CreateProvider(s3);
        var storage = provider.GetRequiredService<IFileStorage>();
        var key = Key;
        await storage.SaveAsync(key, new MemoryStream([1]), "text/plain");
        using Stream oversized = seekable ? new MemoryStream(new byte[17]) : new ForwardOnlyStream(new byte[17]);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(key, oversized, "text/plain"));
        Assert.Equal(new byte[] { 1 }, await Read(storage, key));
        var missing = Key;
        using Stream other = seekable ? new MemoryStream(new byte[17]) : new ForwardOnlyStream(new byte[17]);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(missing, other, "text/plain"));
        Assert.Null(await storage.OpenReadAsync(missing));
        Assert.False(await storage.ExistsAsync(missing));
        using Stream boundary = seekable ? new MemoryStream(new byte[16]) : new ForwardOnlyStream(new byte[16]);
        await storage.SaveAsync(key, boundary, "text/plain");
        Assert.Equal(new byte[16], await Read(storage, key));
    }

    [Fact]
    public async Task TemporaryUrlIsFetchableAndRejectsTamperingAndExpiry()
    {
        using var provider = fixture.CreateProvider(s3);
        var storage = provider.GetRequiredService<IFileStorage>();
        var key = Key + "/a + é";
        await storage.SaveAsync(key, new MemoryStream([1, 2]), "text/plain");
        // The positive and tampering checks use a URL that cannot expire under a slow CI runner: with a 2 s lifetime a
        // first request delayed by more than 2 s came back Forbidden and failed the test for the wrong reason.
        var uri = await storage.GetTemporaryUrlAsync(key, TimeSpan.FromMinutes(5));
        if (!s3) { Assert.Null(uri); return; }
        Assert.NotNull(uri);
        Assert.Equal("http", uri.Scheme);
        using var http = new HttpClient();
        using var response = await http.GetAsync(uri);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new byte[] { 1, 2 }, await response.Content.ReadAsByteArrayAsync());
        Assert.Null(response.Content.Headers.ContentDisposition);
        var tampered = new Uri(uri.AbsoluteUri.Replace("X-Amz-Signature=", "X-Amz-Signature=0", StringComparison.Ordinal));
        Assert.NotEqual(uri, tampered);
        using var invalidResponse = await http.GetAsync(tampered);
        Assert.Equal(HttpStatusCode.Forbidden, invalidResponse.StatusCode);
        // Expiry is checked on a separate short-lived URL. The server validates expiry with its own clock; a
        // container/VM clock that lags the host by a few seconds must not make this flaky, so wait for the URL to
        // stop working instead of a fixed delay.
        var shortLived = await storage.GetTemporaryUrlAsync(key, TimeSpan.FromSeconds(2));
        Assert.NotNull(shortLived);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        HttpStatusCode last;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            using var expiredResponse = await http.GetAsync(shortLived);
            last = expiredResponse.StatusCode;
        }
        while (last != HttpStatusCode.Forbidden && DateTime.UtcNow < deadline);
        Assert.Equal(HttpStatusCode.Forbidden, last);
    }

    private static async Task<byte[]> Read(IFileStorage storage, string key)
    {
        await using var stream = await storage.OpenReadAsync(key);
        Assert.NotNull(stream);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    private sealed class ForwardOnlyStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    }
}

[Collection("Storage")]
public sealed class LocalFileStorageContractTests(StorageFixture fixture) : FileStorageContractTests(fixture, false);

[Collection("Storage")]
public sealed class S3FileStorageContractTests(StorageFixture fixture) : FileStorageContractTests(fixture, true);
