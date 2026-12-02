using Amazon.S3;
using Amazon.S3.Model;
using NSubstitute;
using ModularMonolith.Shared.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.UnitTests.Shared.Storage;

public sealed class FileStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "storage-unit-" + Guid.NewGuid().ToString("N"));

    public static TheoryData<string?> InvalidKeys => new()
    {
        null, "", "../x", "a/../../x", "/absolute", "C:/absolute", "a\\b", ".", "a/./b",
        "a//b", "a/", "a\nb", "%2e%2e/x", "a/%2E%2E/x", "%252e%252e/x", "a%2fb", new string('é', 513)
    };

    private ServiceProvider Build(params (string Key, string? Value)[] overrides) => BuildWithClient(null, overrides);

    private ServiceProvider BuildWithClient(IAmazonS3? client, params (string Key, string? Value)[] overrides)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local", ["Storage:Local:RootPath"] = _root,
            ["Storage:MaxFileSizeBytes"] = "8"
        };
        foreach (var (key, value) in overrides) settings[key] = value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        if (client is not null) services.AddSingleton(client);
        return services.AddFileStorage(config).BuildServiceProvider();
    }

    [Theory]
    [MemberData(nameof(InvalidKeys))]
    public async Task EveryOperation_RejectsInvalidKeysWithoutChangingExistingData(string? key)
    {
        using var provider = Build();
        var storage = provider.GetRequiredService<IFileStorage>();
        await storage.SaveAsync("kept", new MemoryStream([1, 2]), "application/octet-stream");
        await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(key!, new MemoryStream([3]), "text/plain"));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(key!));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.ExistsAsync(key!));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.DeleteAsync(key!));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.GetTemporaryUrlAsync(key!, TimeSpan.FromMinutes(1)));
        Assert.Equal(new byte[] { 1, 2 }, await Read(storage, "kept"));
        Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void AbsentProvider_RegistersNothing()
    {
        var services = new ServiceCollection().AddFileStorage(new ConfigurationBuilder().Build());
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IFileStorage));
        using var provider = services.BuildServiceProvider();
        provider.GetService<IStartupValidator>()?.Validate();
    }

    [Theory]
    [InlineData("Storage:Provider", "")]
    [InlineData("Storage:Provider", "Other")]
    [InlineData("Storage:Local:RootPath", "")]
    [InlineData("Storage:MaxFileSizeBytes", "0")]
    [InlineData("Storage:MaxFileSizeBytes", "-1")]
    [InlineData("Storage:KeyPrefix", "../bad")]
    [InlineData("Storage:KeyPrefix", "/bad")]
    [InlineData("Storage:KeyPrefix", "bad/")]
    public void InvalidConfiguration_FailsStartup(string key, string value)
    {
        using var provider = Build((key, value));
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
    }

    [Theory]
    [InlineData("Storage:S3:Bucket", "")]
    [InlineData("Storage:S3:Region", "")]
    [InlineData("Storage:S3:ServiceUrl", "ftp://localhost")]
    [InlineData("Storage:S3:ServiceUrl", "http://user:secret@localhost")]
    [InlineData("Storage:S3:SecretKey", "")]
    [InlineData("Storage:S3:AuthenticationRegion", "")]
    public void InvalidS3Configuration_FailsSafelyAtStartup(string key, string value)
    {
        using var provider = Build(S3Settings().Append((key, (string?)value)).ToArray());
        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.DoesNotContain("user:secret", error.ToString());
    }

    private static (string, string?)[] S3Settings(string? url = "http://localhost:8333") =>
    [
        ("Storage:Provider", "S3Compatible"), ("Storage:S3:ServiceUrl", url),
        ("Storage:S3:Bucket", "files"), ("Storage:S3:Region", "us-east-1"),
        ("Storage:S3:AccessKey", "test-access"), ("Storage:S3:SecretKey", "test-secret")
    ];

    [Theory]
    [InlineData("http://localhost:8333", "http")]
    [InlineData("https://localhost:8333", "https")]
    [InlineData(null, "https")]
    public async Task PresignedUrl_UsesEndpointProtocolWithoutNetwork(string? endpoint, string scheme)
    {
        using var provider = Build(S3Settings(endpoint));
        provider.GetRequiredService<IStartupValidator>().Validate();
        var storage = provider.GetRequiredService<IFileStorage>();
        var uri = await storage.GetTemporaryUrlAsync("nested/a + é", TimeSpan.FromMinutes(1));
        Assert.NotNull(uri);
        Assert.Equal(scheme, uri.Scheme);
        Assert.Same(storage, provider.GetRequiredService<IFileStorage>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SizeLimit_RejectsOversizeAndPreservesOldObject(bool seekable)
    {
        using var provider = Build();
        var storage = provider.GetRequiredService<IFileStorage>();
        await storage.SaveAsync("kept", new MemoryStream([1]), "text/plain");
        using Stream content = seekable ? new MemoryStream(new byte[9]) : new NonSeekableStream(new byte[9]);
        var error = await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync("kept", content, "text/plain"));
        Assert.Equal("Local file storage size limit exceeded.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(new byte[] { 1 }, await Read(storage, "kept"));
        Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
        using Stream boundary = seekable ? new MemoryStream(new byte[8]) : new NonSeekableStream(new byte[8]);
        await storage.SaveAsync("boundary", boundary, "text/plain");
        Assert.Equal(new byte[8], await Read(storage, "boundary"));
    }

    [Fact]
    public async Task Local_UsesPrefixAndSupportsOpaqueSpecialCharacters()
    {
        using var provider = Build(("Storage:KeyPrefix", "env/é +"));
        var storage = provider.GetRequiredService<IFileStorage>();
        await storage.SaveAsync("a +/é.txt", new MemoryStream([4]), "text/plain");
        Assert.Equal(new byte[] { 4 }, await Read(storage, "a +/é.txt"));
        Assert.True(File.Exists(Path.Combine(_root, "env", "é +", "a +", "é.txt")));
        Assert.Null(await storage.GetTemporaryUrlAsync("a +/é.txt", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Local_ReadStreamIsReadOnlyAndMissingOperationsAreIdempotent()
    {
        using var provider = Build();
        var storage = provider.GetRequiredService<IFileStorage>();
        Assert.Null(await storage.OpenReadAsync("missing"));
        Assert.False(await storage.ExistsAsync("missing"));
        Assert.False(await storage.DeleteAsync("missing"));
        await storage.SaveAsync("file", new MemoryStream([4]), "text/plain");
        await using (var stream = await storage.OpenReadAsync("file"))
        {
            Assert.NotNull(stream);
            Assert.False(stream.CanWrite);
            Assert.True(stream.CanRead);
        }
        Assert.True(await storage.DeleteAsync("file"));
        Assert.False(await storage.DeleteAsync("file"));
    }

    [Fact]
    public async Task Local_FailedWriteDoesNotExposePartialObject()
    {
        using var provider = Build();
        var storage = provider.GetRequiredService<IFileStorage>();
        await storage.SaveAsync("file", new MemoryStream([4]), "text/plain");
        using var stream = new ObservedFailingStream(async () => Assert.Equal(new byte[] { 4 }, await Read(storage, "file")));
        var error = await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync("file", stream, "text/plain"));
        Assert.DoesNotContain(_root, error.ToString());
        Assert.DoesNotContain("unsafe-detail", error.ToString());
        Assert.Equal(new byte[] { 4 }, await Read(storage, "file"));
        Assert.Single(Directory.GetFiles(_root));
        await storage.SaveAsync("file", new MemoryStream([5]), "text/plain");
        Assert.Equal(new byte[] { 5 }, await Read(storage, "file"));
    }

    [Fact]
    public async Task Local_RejectsSymlinkDirectoriesAndFiles()
    {
        using var provider = Build();
        var storage = provider.GetRequiredService<IFileStorage>();
        using var outsideProvider = Build(("Storage:Local:RootPath", _root + "-outside"));
        var outside = outsideProvider.GetRequiredService<IFileStorage>();
        await outside.SaveAsync("kept", new MemoryStream([1]), "text/plain");
        Directory.CreateDirectory(_root);
        Directory.CreateSymbolicLink(Path.Combine(_root, "link"), _root + "-outside");
        File.CreateSymbolicLink(Path.Combine(_root, "file-link"), Path.Combine(_root + "-outside", "kept"));
        foreach (var key in new[] { "link/kept", "file-link" })
        {
            await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(key));
            await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(key, new MemoryStream([2]), "text/plain"));
            await Assert.ThrowsAsync<FileStorageException>(() => storage.DeleteAsync(key));
            await Assert.ThrowsAsync<FileStorageException>(() => storage.ExistsAsync(key));
        }
        Assert.Equal(new byte[] { 1 }, await Read(outside, "kept"));
    }

    [Fact]
    public async Task RelativeRoot_ResolvesAgainstBaseDirectory()
    {
        var relative = "storage-relative-" + Guid.NewGuid().ToString("N");
        var expected = Path.Combine(AppContext.BaseDirectory, relative);
        try
        {
            using var provider = Build(("Storage:Local:RootPath", relative));
            var storage = provider.GetRequiredService<IFileStorage>();
            await storage.SaveAsync("file", new MemoryStream([1]), "text/plain");
            Assert.True(File.Exists(Path.Combine(expected, "file")));
            Assert.Equal(new byte[] { 1 }, await Read(storage, "file"));
            using var scope = provider.CreateScope();
            Assert.Same(storage, scope.ServiceProvider.GetRequiredService<IFileStorage>());
        }
        finally { if (Directory.Exists(expected)) Directory.Delete(expected, true); }
    }

    [Fact]
    public void Defaults_AndS3ClientLifetimeAreStable()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local", ["Storage:Local:RootPath"] = _root
        }).Build();
        using var local = new ServiceCollection().AddFileStorage(config).BuildServiceProvider();
        var options = local.GetRequiredService<IOptions<FileStorageOptions>>().Value;
        Assert.Equal(26_214_400, options.MaxFileSizeBytes);
        Assert.Equal("", options.KeyPrefix);
        using var provider = Build(S3Settings());
        using var scope = provider.CreateScope();
        var client = provider.GetRequiredService<IAmazonS3>();
        Assert.Same(client, scope.ServiceProvider.GetRequiredService<IAmazonS3>());
        var s3Config = Assert.IsType<AmazonS3Config>(client.Config);
        Assert.True(s3Config.ForcePathStyle);
        Assert.Equal("us-east-1", s3Config.AuthenticationRegion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S3_SizeLimitNeverCallsProvider(bool seekable)
    {
        var client = Substitute.For<IAmazonS3>();
        using var provider = BuildWithClient(client, S3Settings());
        var storage = provider.GetRequiredService<IFileStorage>();
        using Stream input = seekable ? new MemoryStream(new byte[9]) : new NonSeekableStream(new byte[9]);
        var error = await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync("file", input, "text/plain"));
        Assert.Equal(FileStorageFailure.SizeLimitExceeded, error.Failure);
        Assert.Equal("S3Compatible file storage size limit exceeded.", error.Message);
        Assert.Empty(client.ReceivedCalls());
    }

    [Fact]
    public async Task S3_MapsProviderFailuresWithoutLeakingRequestDetails()
    {
        var client = Substitute.For<IAmazonS3>();
        var failure = new AmazonS3Exception("unsafe-secret /absolute/path?signature=unsafe");
        client.GetObjectAsync(Arg.Any<GetObjectRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<GetObjectResponse>(failure));
        client.GetObjectMetadataAsync(Arg.Any<GetObjectMetadataRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<GetObjectMetadataResponse>(failure));
        client.PutObjectAsync(Arg.Any<PutObjectRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<PutObjectResponse>(failure));
        client.GetPreSignedURLAsync(Arg.Any<GetPreSignedUrlRequest>()).Returns(Task.FromException<string>(failure));
        using var provider = BuildWithClient(client, S3Settings());
        var storage = provider.GetRequiredService<IFileStorage>();
        Func<Task>[] operations =
        [
            () => storage.SaveAsync("file", new MemoryStream([1]), "text/plain"),
            () => storage.OpenReadAsync("file"), () => storage.ExistsAsync("file"),
            () => storage.DeleteAsync("file"), () => storage.GetTemporaryUrlAsync("file", TimeSpan.FromMinutes(1))
        ];
        foreach (var operation in operations)
        {
            var error = await Assert.ThrowsAsync<FileStorageException>(operation);
            Assert.Equal(FileStorageFailure.ProviderFailure, error.Failure);
            Assert.Equal("S3Compatible file storage operation failed.", error.Message);
            Assert.Null(error.InnerException);
            Assert.DoesNotContain("unsafe", error.ToString());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(604801)]
    public async Task UrlLifetimeMustBePositiveAndAtMostSevenDays(int seconds)
    {
        using var provider = Build();
        var storage = provider.GetRequiredService<IFileStorage>();
        var error = await Assert.ThrowsAsync<FileStorageException>(() => storage.GetTemporaryUrlAsync("file", TimeSpan.FromSeconds(seconds)));
        Assert.Equal(FileStorageFailure.InvalidLifetime, error.Failure);
    }

    internal static async Task<byte[]> Read(IFileStorage storage, string key)
    {
        await using var stream = await storage.OpenReadAsync(key);
        Assert.NotNull(stream);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-outside")) Directory.Delete(_root + "-outside", true);
    }

    private sealed class ObservedFailingStream(Func<Task> observe) : NonSeekableStream(new byte[1])
    {
        private bool _read;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_read) { await observe(); throw new IOException("unsafe-detail"); }
            _read = true;
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}

internal class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
{
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
}
