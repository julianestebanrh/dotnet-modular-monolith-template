using System.Security.Cryptography;
using System.Text.Json;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Files;

[Collection("Integration")]
public sealed class FileAccessTests(IntegrationTestFixture fixture)
{
    private static readonly byte[] Bytes = [0, 1, 2, 255, 42];
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Bytes));
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task Ready_RoundTripsMetadataBytesAndLocalUrl_WithoutTrackingOrLeakingStorageFields()
    {
        var file = await Seed(FileStatus.Ready, saveBytes: true);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var metadata = await access.GetMetadataAsync(file.OwnerModule, file.Id.Value);
        metadata.IsError.Should().BeFalse();
        metadata.Value.Should().BeEquivalentTo(new FileMetadata(file.Id.Value, file.OwnerType, file.OwnerId,
            "application/pdf", Bytes.Length, Hash, FileAccessStatus.Ready, "invoice", "v1", file.CreatedAt, file.UpdatedAt));
        typeof(FileMetadata).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(
            "Id", "OwnerType", "OwnerId", "ContentType", "Size", "Sha256", "Status", "TemplateKey", "TemplateVersion", "CreatedAt", "UpdatedAt");
        var json = JsonSerializer.Serialize(metadata.Value);
        json.Should().NotContain(file.StorageKey!).And.NotContain("StorageProvider").And.NotContain("SafeError");
        (await access.FindByIdempotencyKeyAsync(file.OwnerModule, file.IdempotencyKey)).Value.Should().Be(metadata.Value);
        await AssertBytes(access, file);
        var url = await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime);
        url.IsError.Should().BeFalse();
        url.Value.Should().BeNull();
        scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>().ChangeTracker.Entries().Should().BeEmpty();
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(metadata.Value);
    }

    [Fact]
    public async Task WrongOrUnknownOwner_AndMissingId_ReturnIdenticalNotFoundAcrossAllReads()
    {
        var file = await Seed(FileStatus.Ready, saveBytes: true);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var before = (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value;
        var expected = Error.NotFound("files.not_found", "File not found.");
        foreach (var owner in new[] { "other-" + file.OwnerModule, file.OwnerModule.ToUpperInvariant() })
        {
            (await access.GetMetadataAsync(owner, file.Id.Value)).FirstError.Should().Be(expected);
            (await access.OpenReadAsync(owner, file.Id.Value)).FirstError.Should().Be(expected);
            (await access.GetTemporaryUrlAsync(owner, file.Id.Value, Lifetime)).FirstError.Should().Be(expected);
            (await access.FindByIdempotencyKeyAsync(owner, file.IdempotencyKey)).FirstError.Should().Be(expected);
        }
        var missing = Guid.NewGuid();
        (await access.GetMetadataAsync(file.OwnerModule, missing)).FirstError.Should().Be(expected);
        (await access.OpenReadAsync(file.OwnerModule, missing)).FirstError.Should().Be(expected);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, missing, Lifetime)).FirstError.Should().Be(expected);
        (await access.FindByIdempotencyKeyAsync(file.OwnerModule, Guid.NewGuid().ToString())).FirstError.Should().Be(expected);
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(before);
        await AssertBytes(access, file);
    }

    [Fact]
    public async Task IdempotencyLookup_IsScopedByOwner_AndExact()
    {
        var key = Guid.NewGuid().ToString();
        var first = await Seed(FileStatus.Pending, idempotencyKey: key);
        var second = await Seed(FileStatus.Pending, idempotencyKey: key);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        (await access.FindByIdempotencyKeyAsync(first.OwnerModule, key)).Value.Id.Should().Be(first.Id.Value);
        (await access.FindByIdempotencyKeyAsync(second.OwnerModule, key)).Value.Id.Should().Be(second.Id.Value);
        (await access.FindByIdempotencyKeyAsync(first.OwnerModule, " " + key)).FirstError.Code.Should().Be("files.not_found");
    }

    [Theory]
    [InlineData(FileStatus.Pending, FileAccessStatus.Pending)]
    [InlineData(FileStatus.Processing, FileAccessStatus.Processing)]
    [InlineData(FileStatus.Failed, FileAccessStatus.Failed)]
    public async Task NonReady_ExposesMetadataButRejectsStreamAndUrl_WithoutChangingIt(FileStatus status, FileAccessStatus expected)
    {
        var file = await Seed(status);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var metadata = (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value;
        metadata.Status.Should().Be(expected);
        metadata.ContentType.Should().BeEmpty();
        metadata.Sha256.Should().BeNull();
        (await access.FindByIdempotencyKeyAsync(file.OwnerModule, file.IdempotencyKey)).Value.Should().Be(metadata);
        var error = Error.Conflict("files.not_ready", "File is not ready.");
        (await access.OpenReadAsync(file.OwnerModule, file.Id.Value)).FirstError.Should().Be(error);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime)).FirstError.Should().Be(error);
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(metadata);
    }

    [Fact]
    public async Task MissingStorageObject_IsGenericFailureForStreamAndUrl_AndLogsOnlyIdentifiers()
    {
        var file = await Seed(FileStatus.Ready);
        var logs = new AccessLogs();
        using var provider = CreateProvider(logs);
        using var scope = provider.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var before = (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value;
        var error = Error.Failure("files.storage_unavailable", "File storage is unavailable.");
        (await access.OpenReadAsync(file.OwnerModule, file.Id.Value)).FirstError.Should().Be(error);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime)).FirstError.Should().Be(error);
        AssertSafeLogs(logs, file, 2);
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(before);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(604801)]
    public async Task InvalidLifetime_IsValidation_AndLeavesMetadataAndBytesUnchanged(int seconds)
    {
        var file = await Seed(FileStatus.Ready, saveBytes: true);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var before = (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value;
        var result = await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, TimeSpan.FromSeconds(seconds));
        result.FirstError.Should().Be(Error.Validation("files.invalid_lifetime", "URL lifetime must be positive and at most seven days."));
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(before);
        await AssertBytes(access, file);
    }

    [Fact]
    public async Task LifetimeBoundaries_AreAcceptedForLocal()
    {
        var file = await Seed(FileStatus.Ready, saveBytes: true);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        foreach (var lifetime in new[] { TimeSpan.FromTicks(1), TimeSpan.FromDays(7) })
        {
            var result = await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, lifetime);
            result.IsError.Should().BeFalse();
            result.Value.Should().BeNull();
        }
    }

    [Fact]
    public async Task Cancellation_PropagatesThroughEveryRead_WithoutChangingMetadataOrBytes()
    {
        var file = await Seed(FileStatus.Ready, saveBytes: true);
        using var scope = fixture.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var before = (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => access.GetMetadataAsync(file.OwnerModule, file.Id.Value, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => access.FindByIdempotencyKeyAsync(file.OwnerModule, file.IdempotencyKey, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => access.OpenReadAsync(file.OwnerModule, file.Id.Value, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime, cts.Token));
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(before);
        await AssertBytes(access, file);
    }

    [Fact]
    public async Task StorageBoundary_PassesExactKeyAndToken_MapsFailuresAndNeverLogsSecrets()
    {
        var file = await Seed(FileStatus.Ready);
        var storage = new ProbeStorage();
        var logs = new AccessLogs();
        using var provider = CreateProvider(logs, storage);
        using var scope = provider.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var before = (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value;
        using var cts = new CancellationTokenSource();
        var url = await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime, cts.Token);
        url.IsError.Should().BeFalse();
        url.Value.Should().Be(storage.Url);
        storage.LastLifetime.Should().Be(Lifetime);
        await using (var stream = (await access.OpenReadAsync(file.OwnerModule, file.Id.Value, cts.Token)).Value)
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            copy.ToArray().Should().Equal(Bytes);
        }
        storage.Calls.Should().Equal("exists", "url", "open");
        storage.Keys.Should().OnlyContain(key => key == file.StorageKey);
        storage.Tokens.Should().OnlyContain(token => token == cts.Token);
        logs.Entries.Should().BeEmpty();

        storage.Failure = new IOException("sensitive-key /private/path https://storage.test/?secret=credential");
        var error = Error.Failure("files.storage_unavailable", "File storage is unavailable.");
        (await access.OpenReadAsync(file.OwnerModule, file.Id.Value)).FirstError.Should().Be(error);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime)).FirstError.Should().Be(error);
        storage.Failure = new FileStorageException(FileStorageFailure.InvalidLifetime, false);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime)).FirstError
            .Should().Be(Error.Validation("files.invalid_lifetime", "URL lifetime must be positive and at most seven days."));
        storage.Failure = new FileStorageException(FileStorageFailure.ProviderFailure, false);
        (await access.OpenReadAsync(file.OwnerModule, file.Id.Value)).FirstError.Should().Be(error);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime)).FirstError.Should().Be(error);
        AssertSafeLogs(logs, file, 4);
        storage.Failure = new OperationCanceledException(cts.Token);
        await cts.CancelAsync();
        // Cancel from inside storage, after the database read has completed.
        using var active = new CancellationTokenSource();
        storage.CancelDuringCall = active;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => access.OpenReadAsync(file.OwnerModule, file.Id.Value, active.Token));
        logs.Entries.Should().HaveCount(4);
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Should().Be(before);
    }

    [Fact]
    public async Task StoredProviderMismatch_DoesNotReadSameKeyFromCurrentProvider()
    {
        var file = await Seed(FileStatus.Ready, storageProvider: "S3Compatible");
        var storage = new ProbeStorage();
        var logs = new AccessLogs();
        using var provider = CreateProvider(logs, storage);
        using var scope = provider.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var error = Error.Failure("files.storage_unavailable", "File storage is unavailable.");
        (await access.GetMetadataAsync(file.OwnerModule, file.Id.Value)).Value.Status.Should().Be(FileAccessStatus.Ready);
        (await access.OpenReadAsync(file.OwnerModule, file.Id.Value)).FirstError.Should().Be(error);
        (await access.GetTemporaryUrlAsync(file.OwnerModule, file.Id.Value, Lifetime)).FirstError.Should().Be(error);
        storage.Calls.Should().BeEmpty();
        AssertSafeLogs(logs, file, 2);
    }

    private async Task<FileRecord> Seed(FileStatus status, bool saveBytes = false, string? idempotencyKey = null, string storageProvider = "Local")
    {
        var file = FileRecord.Request("billing-" + Guid.NewGuid().ToString("N"), "invoice", Guid.NewGuid().ToString(),
            idempotencyKey ?? Guid.NewGuid().ToString(), "invoice", "v1").Value;
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        if (status != FileStatus.Pending) file.StartProcessing(now, TimeSpan.FromMinutes(5)).IsError.Should().BeFalse();
        if (status == FileStatus.Ready)
            file.MarkReady(storageProvider, $"files/{file.Id.Value:N}/a + é.pdf", "application/pdf", Bytes.Length, Hash, now).IsError.Should().BeFalse();
        if (status == FileStatus.Failed) file.MarkFailed(FileRecord.StorageFailed, now).IsError.Should().BeFalse();
        using var scope = fixture.CreateScope();
        if (saveBytes)
        {
            using var content = new MemoryStream(Bytes);
            await scope.ServiceProvider.GetRequiredService<IFileStorage>().SaveAsync(file.StorageKey!, content, "application/pdf");
        }
        var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        db.FileRecords.Add(file);
        await db.SaveChangesAsync();
        // PostgreSQL timestamps are microsecond precision, so use the persisted public snapshot.
        return await db.FileRecords.AsNoTracking().SingleAsync(f => f.Id == file.Id);
    }

    private ServiceProvider CreateProvider(AccessLogs logs, IFileStorage? storage = null)
    {
        var root = fixture.Factory.Services;
        var config = root.GetRequiredService<IConfiguration>();
        return new ServiceCollection().AddSingleton(config).AddSingleton(logs)
            .AddSingleton(typeof(ILogger<>), typeof(AccessLogger<>))
            .AddSingleton(root.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>())
            .AddSingleton(storage ?? root.GetRequiredService<IFileStorage>())
            .AddFilesModule(config).BuildServiceProvider();
    }

    private static async Task AssertBytes(IFileAccess access, FileRecord file)
    {
        var result = await access.OpenReadAsync(file.OwnerModule, file.Id.Value);
        result.IsError.Should().BeFalse();
        await using var stream = result.Value;
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        copy.ToArray().Should().Equal(Bytes);
    }

    private static void AssertSafeLogs(AccessLogs logs, FileRecord file, int count)
    {
        logs.Entries.Should().HaveCount(count);
        foreach (var (message, exception) in logs.Entries)
        {
            message.Should().Be($"File storage unavailable for file {file.Id.Value} owned by module {file.OwnerModule}");
            exception.Should().BeNull();
        }
    }

    private sealed class AccessLogs
    {
        public List<(string Message, Exception? Exception)> Entries { get; } = [];
    }

    private sealed class AccessLogger<T>(AccessLogs logs) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (typeof(T).Name == "FileAccessService") logs.Entries.Add((formatter(state, exception), exception));
        }
    }

    private sealed class ProbeStorage : IFileStorage
    {
        public Uri Url { get; } = new("https://storage.test/object?secret=credential");
        public Exception? Failure { get; set; }
        public CancellationTokenSource? CancelDuringCall { get; set; }
        public TimeSpan LastLifetime { get; private set; }
        public List<string> Calls { get; } = [];
        public List<string> Keys { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
        {
            Observe("open", key, ct);
            if (Failure is not null) throw Failure;
            return Task.FromResult<Stream?>(new MemoryStream(Bytes));
        }
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default)
        {
            Observe("exists", key, ct);
            return Task.FromResult(true);
        }
        public Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken ct = default)
        {
            Observe("url", key, ct);
            LastLifetime = lifetime;
            if (Failure is not null) throw Failure;
            return Task.FromResult<Uri?>(Url);
        }
        private void Observe(string operation, string key, CancellationToken ct)
        {
            Calls.Add(operation);
            Keys.Add(key);
            Tokens.Add(ct);
            CancelDuringCall?.Cancel();
            ct.ThrowIfCancellationRequested();
        }
    }
}
