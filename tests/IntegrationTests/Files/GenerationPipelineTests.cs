using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ErrorOr;
using Hangfire;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.IntegrationTests.Pdf;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Modules.Files.Jobs;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Files;

[Collection("Integration")]
public sealed class GenerationPipelineTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task OutboxRequest_IsLightweightAndIdempotent_AndEnqueuesOnlyFileId()
    {
        using var host = new PipelineHost(fixture);
        var request = PipelineHost.Request();
        await host.Emit(request);
        await host.Dispatch();
        var file = await host.Find(request.IdempotencyKey);
        file.Status.Should().Be(FileStatus.Pending);
        file.TemplateKey.Should().Be(request.TemplateKey);
        file.TemplateVersion.Should().BeNull();
        host.Renderer.Calls.Should().Be(0);
        var job = host.Queue.Jobs.Should().ContainSingle().Subject;
        job.Type.Name.Should().Be("GenerateFileJob");
        job.Method.Name.Should().Be("ExecuteAsync");
        job.Args.Should().Equal(file.Id.Value, null);
        await host.Emit(request);
        await host.Dispatch();
        (await host.Find(request.IdempotencyKey)).Id.Should().Be(file.Id);
        host.Queue.Jobs.Should().HaveCount(2, "redelivery may enqueue again; execution is idempotent");
        using var scope = host.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>().FileRecords
            .CountAsync(f => f.OwnerModule == request.OwnerModule && f.IdempotencyKey == request.IdempotencyKey)).Should().Be(1);
        host.Renderer.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrentRequestDeliveries_ReuseUniqueRecord_AndSkipProcessingAndReady()
    {
        using var host = new PipelineHost(fixture);
        var request = PipelineHost.Request();
        async Task Deliver()
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IEventHandler<FileGenerationRequestedEvent>>()
                .HandleAsync(request, CancellationToken.None);
        }
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Deliver()));
        var file = await host.Find(request.IdempotencyKey);
        host.Queue.Jobs.Should().HaveCount(8);
        host.Queue.Jobs.Should().OnlyContain(j => (Guid)j.Args[0] == file.Id.Value);
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            var tracked = await db.FileRecords.SingleAsync(f => f.Id == file.Id);
            var now = TimeProvider.System.GetUtcNow().UtcDateTime;
            tracked.StartProcessing(now, TimeSpan.FromMinutes(10)).IsError.Should().BeFalse();
            await db.SaveChangesAsync();
            await Deliver();
            host.Queue.Jobs.Should().HaveCount(8);
            tracked.MarkReady("Local", "files/test-object", "application/pdf", 0, new string('a', 64), now).IsError.Should().BeFalse();
            await db.SaveChangesAsync();
            await Deliver();
            host.Queue.Jobs.Should().HaveCount(8);
        }
        host.Renderer.Calls.Should().Be(0);
        host.Storage.SaveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Generate_StoresPdfAndMetadata_AtomicallyEnqueuesReady_AndDeliversIt()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        await host.Execute(file);
        var ready = await host.Find(file.IdempotencyKey);
        ready.Status.Should().Be(FileStatus.Ready);
        ready.StorageProvider.Should().Be("Local");
        ready.StorageKey.Should().StartWith($"files/{file.Id.Value:N}/").And.EndWith(".pdf");
        ready.ContentType.Should().Be("application/pdf");
        ready.Size.Should().Be(PipelineHost.PdfBytes.Length);
        ready.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(PipelineHost.PdfBytes)));
        ready.TemplateVersion.Should().Be("7");
        host.Storage.LastKey.Should().Be(ready.StorageKey);
        host.Storage.LastContentType.Should().Be("application/pdf");
        host.Storage.SaveCalls.Should().Be(1);
        await using var stored = await host.Services.GetRequiredService<IFileStorage>().OpenReadAsync(ready.StorageKey!);
        using var copy = new MemoryStream();
        await stored!.CopyToAsync(copy);
        copy.ToArray().Should().Equal(PipelineHost.PdfBytes);
        var messages = await host.Events<FileReadyEvent>(file);
        messages.Should().ContainSingle().Which.Should().Be(new FileReadyEvent(file.Id.Value, file.OwnerModule,
            file.OwnerType, file.OwnerId, file.IdempotencyKey, "application/pdf", PipelineHost.PdfBytes.Length));
        await host.Dispatch();
        host.Delivered.Events.Should().ContainSingle(e => e.FileId == file.Id.Value);
        host.AssertSafeLogs(file);
    }

    [Fact]
    public async Task Generate_UsesADistinctObjectKeyForEveryAttempt()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        await host.Execute(file);
        var first = (await host.Find(file.IdempotencyKey)).StorageKey!;
        await host.Services.GetRequiredService<IFileStorage>().DeleteAsync(first);

        await host.Execute(file);

        var second = (await host.Find(file.IdempotencyKey)).StorageKey!;
        second.Should().NotBe(first, "a late writer must never overwrite the object a winning attempt published");
        second.Should().StartWith($"files/{file.Id.Value:N}/");
    }

    [Fact]
    public async Task Generate_WhenCompletionLosesTheClaim_DeletesTheObjectItUploaded()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        host.Renderer.OnRender = async () =>
        {
            // Another worker touches the record while this one renders, so this completion loses on xmin.
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>().FileRecords
                .Where(f => f.Id == file.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.UpdatedAt, DateTime.UtcNow));
        };

        await host.Execute(file);

        host.Storage.SaveCalls.Should().Be(1);
        (await host.Services.GetRequiredService<IFileStorage>().ExistsAsync(host.Storage.LastKey!))
            .Should().BeFalse("the losing attempt must not leave an unpublished object behind");
        (await host.Find(file.IdempotencyKey)).Status.Should().Be(FileStatus.Processing);
        (await host.Events<FileReadyEvent>(file)).Should().BeEmpty();
    }

    [Fact]
    public async Task Execute_WhenAnotherClaimIsStillLive_SchedulesARecoveryRunAtLeaseExpiry()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        var claimedAt = TimeProvider.System.GetUtcNow().UtcDateTime;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            var tracked = await db.FileRecords.SingleAsync(f => f.Id == file.Id);
            tracked.StartProcessing(claimedAt, TimeSpan.FromMinutes(10)).IsError.Should().BeFalse();
            await db.SaveChangesAsync();
        }
        var jobsBefore = host.Queue.Jobs.Count;

        await host.Execute(file);

        host.Renderer.Calls.Should().Be(0, "a live claim must not be bypassed");
        host.Queue.Jobs.Count.Should().Be(jobsBefore + 1, "the early retry must leave a later execution behind");
        var scheduled = host.Queue.States.Last().Should().BeOfType<ScheduledState>().Subject;
        scheduled.EnqueueAt.Should().BeCloseTo(claimedAt.AddMinutes(10), TimeSpan.FromMinutes(1));
        host.Queue.Jobs.Last().Method.Name.Should().Be("ExecuteAsync");
        host.Queue.Jobs.Last().Args.Should().Equal(file.Id.Value, null);
    }

    [Fact]
    public async Task Ready_IsReusedWithoutRenderOrEvent_AndMissingObjectRegenerates()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        await host.Execute(file);
        var before = await host.Find(file.IdempotencyKey);
        await host.Execute(file);
        host.Renderer.Calls.Should().Be(1);
        (await host.Find(file.IdempotencyKey)).Should().BeEquivalentTo(before);
        (await host.Events<FileReadyEvent>(file)).Should().ContainSingle();
        await host.Services.GetRequiredService<IFileStorage>().DeleteAsync(before.StorageKey!);
        await host.Execute(file);
        host.Renderer.Calls.Should().Be(2);
        (await host.Find(file.IdempotencyKey)).Status.Should().Be(FileStatus.Ready);
        (await host.Events<FileReadyEvent>(file)).Should().HaveCount(2);
    }

    [Theory]
    [InlineData("unknown", FileRecord.TemplateNotFound)]
    [InlineData("foreign", FileRecord.TemplateNotFound)]
    [InlineData("unavailable", FileRecord.ModelUnavailable)]
    [InlineData("wrong-model", FileRecord.TemplateFailed)]
    [InlineData("bad-liquid", FileRecord.TemplateFailed)]
    [InlineData("rejected", FileRecord.RenderRejected)]
    [InlineData("too-large", FileRecord.GenerationFailed)]
    public async Task PermanentFailure_PersistsOnlyWhitelistAndEmitsFailure_WithoutThrowing(string scenario, string reason)
    {
        using var host = new PipelineHost(fixture, scenario);
        var file = await host.Seed(scenario == "unknown" ? "unknown-key" : PipelineHost.TemplateKey);
        await host.Execute(file);
        await host.AssertFailure(file, reason);
        host.AssertSafeLogs(file);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task TransientFailure_IsImmediatelyRetryable_AndOnlyFinalAttemptEmitsFailure(int retryCount, bool final)
    {
        using var host = new PipelineHost(fixture, "unavailable-renderer");
        var file = await host.Seed();
        if (final) await host.Execute(file, retryCount);
        else await Assert.ThrowsAnyAsync<Exception>(() => host.Execute(file, retryCount));
        var failed = await host.Find(file.IdempotencyKey);
        failed.Status.Should().Be(FileStatus.Failed);
        failed.SafeError.Should().Be(FileRecord.PdfServiceUnavailable);
        (await host.Events<FileGenerationFailedEvent>(file)).Should().HaveCount(final ? 1 : 0);
        if (!final)
        {
            host.Renderer.Failure = null;
            await host.Execute(file, retryCount + 1);
            (await host.Find(file.IdempotencyKey)).Status.Should().Be(FileStatus.Ready);
            host.Renderer.Calls.Should().Be(2);
            (await host.Events<FileReadyEvent>(file)).Should().ContainSingle();
            (await host.Events<FileGenerationFailedEvent>(file)).Should().BeEmpty();
        }
        host.AssertSafeLogs(file);
    }

    [Fact]
    public async Task ConcurrentJobs_OnlyOneClaimsRendersAndEmits()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Renderer.OnRender = async () => { entered.TrySetResult(); await release.Task; };
        var first = host.Execute(file);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try { await host.Execute(file); }
        finally { release.TrySetResult(); }
        await first;
        host.Renderer.Calls.Should().Be(1);
        (await host.Events<FileReadyEvent>(file)).Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessingLease_SkipsFreshAndReclaimsStale(bool stale)
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            var tracked = await db.FileRecords.SingleAsync(f => f.Id == file.Id);
            tracked.StartProcessing(TimeProvider.System.GetUtcNow().UtcDateTime, TimeSpan.FromMinutes(10)).IsError.Should().BeFalse();
            await db.SaveChangesAsync();
            if (stale)
            {
                var old = TimeProvider.System.GetUtcNow().UtcDateTime.AddMinutes(-11);
                await db.FileRecords.Where(f => f.Id == file.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.UpdatedAt, old));
            }
        }
        var before = await host.Find(file.IdempotencyKey);
        await host.Execute(file);
        host.Renderer.Calls.Should().Be(stale ? 1 : 0);
        var after = await host.Find(file.IdempotencyKey);
        after.Status.Should().Be(stale ? FileStatus.Ready : FileStatus.Processing);
        (await host.Events<FileReadyEvent>(file)).Should().HaveCount(stale ? 1 : 0);
        if (!stale) after.Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task MissingFile_DoesNothing_AndUnexpectedFailureNeverLeaksExceptionText()
    {
        using var host = new PipelineHost(fixture);
        await host.Execute(Guid.NewGuid());
        host.Renderer.Calls.Should().Be(0);
        var file = await host.Seed();
        host.Renderer.Failure = new IOException(PipelineHost.Secret);
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => host.Execute(file));
        failure.ToString().Should().NotContain(PipelineHost.Secret);
        (await host.Find(file.IdempotencyKey)).SafeError.Should().Be(FileRecord.GenerationFailed);
        (await host.Events<FileGenerationFailedEvent>(file)).Should().BeEmpty();
        await host.Execute(file, 2);
        await host.AssertFailure(file, FileRecord.GenerationFailed);
        host.AssertSafeLogs(file);
    }

    [Theory]
    [InlineData(FileStorageFailure.SizeLimitExceeded, 0, true)]
    [InlineData(FileStorageFailure.ProviderFailure, 0, false)]
    [InlineData(FileStorageFailure.ProviderFailure, 2, true)]
    public async Task StorageFailures_ReleaseClaim_AndEmitOnlyWhenPermanentOrExhausted(FileStorageFailure category, int retryCount, bool terminal)
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        host.Storage.SaveFailure = new FileStorageException(category, false);
        if (terminal) await host.Execute(file, retryCount);
        else await Assert.ThrowsAnyAsync<Exception>(() => host.Execute(file, retryCount));
        var failed = await host.Find(file.IdempotencyKey);
        failed.Status.Should().Be(FileStatus.Failed);
        failed.SafeError.Should().Be(FileRecord.StorageFailed);
        failed.TemplateVersion.Should().BeNull();
        (await host.Events<FileGenerationFailedEvent>(file)).Should().HaveCount(terminal ? 1 : 0);
        (await host.Events<FileReadyEvent>(file)).Should().BeEmpty();
        host.AssertSafeLogs(file);
    }

    [Fact]
    public async Task ShutdownCancellation_LeavesProcessingForLease_WithoutFailureEvent()
    {
        using var host = new PipelineHost(fixture);
        using var shutdown = new CancellationTokenSource();
        var file = await host.Seed();
        host.Renderer.OnRender = () =>
        {
            shutdown.Cancel();
            throw new OperationCanceledException(shutdown.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Execute(file.Id.Value, 2, shutdown.Token));
        var abandoned = await host.Find(file.IdempotencyKey);
        abandoned.Status.Should().Be(FileStatus.Processing);
        abandoned.SafeError.Should().BeNull();
        (await host.Events<FileGenerationFailedEvent>(file)).Should().BeEmpty();
        (await host.Events<FileReadyEvent>(file)).Should().BeEmpty();
        host.Storage.SaveCalls.Should().Be(0);
        host.AssertSafeLogs(file);
    }

    [Fact]
    public async Task ReadyProviderMismatch_RegeneratesOnCurrentProvider_InsteadOfReusingOldObject()
    {
        using var host = new PipelineHost(fixture);
        var file = await host.Seed();
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            var tracked = await db.FileRecords.SingleAsync(f => f.Id == file.Id);
            var now = TimeProvider.System.GetUtcNow().UtcDateTime;
            tracked.StartProcessing(now, TimeSpan.FromMinutes(10)).IsError.Should().BeFalse();
            tracked.MarkReady("S3Compatible", "private/old-location", "application/pdf", 5, new string('a', 64), now).IsError.Should().BeFalse();
            await db.SaveChangesAsync();
        }
        await host.Execute(file);
        var ready = await host.Find(file.IdempotencyKey);
        ready.Status.Should().Be(FileStatus.Ready);
        ready.StorageProvider.Should().Be("Local");
        host.Storage.ExistsCalls.Should().Be(0, "the configured provider must not probe another provider's key");
        host.Renderer.Calls.Should().Be(1);
        (await host.Events<FileReadyEvent>(file)).Should().ContainSingle();
    }

    [Fact]
    public async Task RealGotenberg_StoresValidPdf_WithUnicodeAndUploadedAsset()
    {
        var gotenberg = new GotenbergFixture();
        try
        {
            await gotenberg.InitializeAsync();
            using var pdfServices = gotenberg.CreateProvider();
            using var host = new PipelineHost(fixture, renderer: pdfServices.GetRequiredService<IPdfRenderer>());
            var file = await host.Seed();
            await host.Execute(file);
            var ready = await host.Find(file.IdempotencyKey);
            ready.Status.Should().Be(FileStatus.Ready);
            await using var pdf = await host.Services.GetRequiredService<IFileStorage>().OpenReadAsync(ready.StorageKey!);
            var header = new byte[5];
            (await pdf!.ReadAsync(header)).Should().Be(5);
            header.Should().Equal("%PDF-"u8.ToArray());
            ready.Size.Should().BeGreaterThan(1024);
            (await host.Events<FileReadyEvent>(file)).Should().ContainSingle();
        }
        finally { await gotenberg.DisposeAsync(); }
    }
}

internal sealed class PipelineHost : IDisposable
{
    public const string TemplateKey = "tests.pdf";
    public const string Secret = "private-model /private/storage https://secret.test/?token=private";
    public static readonly byte[] PdfBytes = "%PDF-1.7 test content"u8.ToArray();
    private readonly WebApplicationFactory<Program> _factory;
    public RecordingJobs Queue { get; } = new();
    public RecordingRenderer Renderer { get; } = new();
    public ReadyReceiver Delivered { get; } = new();
    public GenerationStorage Storage { get; }
    private readonly GenerationLogs _logs = new();
    public IServiceProvider Services => _factory.Services;

    public PipelineHost(IntegrationTestFixture fixture, string scenario = "success", IPdfRenderer? renderer = null)
    {
        Storage = new GenerationStorage(fixture.Factory.Services.GetRequiredService<IFileStorage>());
        Renderer.Failure = scenario switch
        {
            "rejected" => new PdfRenderException(PdfRenderFailure.Rejected),
            "too-large" => new PdfRenderException(PdfRenderFailure.TooLarge),
            "unavailable-renderer" => new PdfRenderException(PdfRenderFailure.ServiceUnavailable),
            _ => null
        };
        _factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            // Recurring Outbox processing is driven explicitly; never race the real server.
            foreach (var service in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                         (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true ||
                          d.ImplementationFactory?.Method.DeclaringType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true)).ToArray())
                services.Remove(service);
            services.RemoveAll<IBackgroundJobClient>();
            services.AddSingleton<IBackgroundJobClient>(Queue);
            services.RemoveAll<IPdfRenderer>();
            services.AddSingleton(renderer ?? Renderer);
            services.RemoveAll<IFileStorage>();
            services.AddSingleton<IFileStorage>(Storage);
            services.AddSingleton<IPdfTemplate>(new OwnerTemplate(scenario));
            var ownerProvider = new OwnerProvider(scenario);
            services.AddSingleton<IPdfModelProvider<OwnerModel>>(ownerProvider);
            services.AddSingleton<IPdfModelProvider>(ownerProvider);
            services.AddTemplateModel<OwnerModel>();
            services.AddSingleton<IEventHandler<FileReadyEvent>>(Delivered);
            // Serilog does not forward host logs to added providers by default. Capture the
            // job's typed logger explicitly so safety assertions cannot pass on an empty sink.
            services.AddSingleton<ILogger<GenerateFileJob>>(_logs.JobLogger);
        }));
    }

    public static FileGenerationRequestedEvent Request(string? key = null) => new("tests.owner", "document",
        Guid.NewGuid().ToString(), key ?? TemplateKey, Guid.NewGuid().ToString());

    public async Task Emit(FileGenerationRequestedEvent request)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        db.OutboxMessages.Add(OutboxMessage.Create(request, TimeProvider.System.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync();
    }

    public async Task<FileRecord> Seed(string? key = null)
    {
        var request = Request(key);
        using var scope = Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<IEventHandler<FileGenerationRequestedEvent>>();
        await handler.HandleAsync(request, CancellationToken.None);
        return await Find(request.IdempotencyKey);
    }

    public async Task<FileRecord> Find(string key)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>().FileRecords.AsNoTracking()
            .SingleAsync(f => f.OwnerModule == "tests.owner" && f.IdempotencyKey == key);
    }

    public Task Execute(FileRecord file, int retryCount = 0) => Execute(file.Id.Value, retryCount);

    public async Task Execute(Guid id, int retryCount = 0, CancellationToken ct = default)
    {
        var job = Services.GetRequiredService<GenerateFileJob>();
        using var connection = Services.GetRequiredService<JobStorage>().GetConnection();
        var backgroundJob = new BackgroundJob(Guid.NewGuid().ToString(), Job.FromExpression<GenerateFileJob>(j => j.ExecuteAsync(id, null)),
            TimeProvider.System.GetUtcNow().UtcDateTime, new Dictionary<string, string> { ["RetryCount"] = retryCount.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        var context = new PerformContext(Services.GetRequiredService<JobStorage>(), connection, backgroundJob, new TestCancellationToken(ct));
        await job.ExecuteAsync(id, context);
    }

    public async Task Dispatch()
    {
        // Batches are shared with earlier tests and have a limit of 20.
        for (var i = 0; i < 5; i++)
            await Services.GetRequiredService<ProcessOutboxMessagesJob>().Execute();
    }

    public async Task<List<T>> Events<T>(FileRecord file)
    {
        using var scope = Services.CreateScope();
        var type = typeof(T).GetCustomAttribute<EventTypeNameAttribute>()!.Name;
        var contents = await scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>().OutboxMessages.AsNoTracking()
            .Where(m => m.Type == type).Select(m => m.Content).ToListAsync();
        return contents.Select(c => JsonSerializer.Deserialize<T>(c)!).Where(e =>
            (Guid)typeof(T).GetProperty("FileId")!.GetValue(e)! == file.Id.Value).ToList();
    }

    public async Task AssertFailure(FileRecord file, string reason)
    {
        var failed = await Find(file.IdempotencyKey);
        failed.Status.Should().Be(FileStatus.Failed);
        failed.SafeError.Should().Be(reason);
        failed.StorageKey.Should().BeNull();
        (await Events<FileReadyEvent>(file)).Should().BeEmpty();
        (await Events<FileGenerationFailedEvent>(file)).Should().ContainSingle().Which.Should().Be(
            new FileGenerationFailedEvent(file.Id.Value, file.OwnerModule, file.OwnerType, file.OwnerId, file.IdempotencyKey, reason));
    }

    public void AssertSafeLogs(FileRecord file)
    {
        _logs.Entries.Should().NotBeEmpty("success and failure diagnostics must actually be captured");
        foreach (var (text, error) in _logs.Entries)
        {
            text.Should().NotContain(Secret).And.NotContain(file.OwnerId).And.NotContain(file.IdempotencyKey)
                .And.NotContain("<html>").And.NotContain($"files/{file.Id.Value:N}.pdf");
            error.Should().BeNull();
        }
    }

    public void Dispose() => _factory.Dispose();

    private sealed class TestCancellationToken(CancellationToken token) : IJobCancellationToken
    {
        public CancellationToken ShutdownToken => token;
        public void ThrowIfCancellationRequested() => token.ThrowIfCancellationRequested();
    }

    public sealed record OwnerModel(string Text);
    private sealed class OwnerTemplate(string scenario) : IPdfTemplate
    {
        public string OwnerModule => scenario == "foreign" ? "another.owner" : "tests.owner";
        public string Key => TemplateKey;
        public int Version => 7;
        public string HtmlSource => scenario == "bad-liquid" ? "{% invalid %}" :
            "<html><head><meta charset='utf-8'><link rel='stylesheet' href='style.css'></head><body>Julián 山田 {{ Model.Text }}</body></html>";
        public IReadOnlyList<PdfAsset> Assets => [new("style.css", Encoding.UTF8.GetBytes("body { color: #123456; }"))];
        public PdfPageOptions? Page => null;
        public Type ModelType => typeof(OwnerModel);
    }

    private sealed class OwnerProvider(string scenario) : IPdfModelProvider<OwnerModel>
    {
        public string TemplateKey => PipelineHost.TemplateKey;
        public Task<ErrorOr<OwnerModel>> GetModelAsync(PdfModelRequest request, CancellationToken ct) =>
            Task.FromResult<ErrorOr<OwnerModel>>(scenario == "unavailable"
                ? Error.NotFound("tests.unavailable", Secret) : new OwnerModel(Secret));
        Task<ErrorOr<object>> IPdfModelProvider.GetModelAsync(PdfModelRequest request, CancellationToken ct) =>
            scenario == "wrong-model" ? Task.FromResult<ErrorOr<object>>((object)new object()) : Bridge(request, ct);
        private async Task<ErrorOr<object>> Bridge(PdfModelRequest request, CancellationToken ct)
        {
            var result = await GetModelAsync(request, ct);
            if (result.IsError) return result.Errors;
            return (object)result.Value;
        }
    }

    public sealed class RecordingRenderer : IPdfRenderer
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public Exception? Failure { get; set; }
        public Func<Task>? OnRender { get; set; }
        public async Task<Stream> RenderAsync(PdfRenderRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            if (OnRender is not null) await OnRender();
            if (Failure is not null) throw Failure;
            request.Html.Should().Contain("Julián 山田").And.Contain(Secret);
            request.Assets.Should().ContainSingle(a => a.FileName == "style.css");
            return new MemoryStream(PdfBytes);
        }
    }

    public sealed class GenerationStorage(IFileStorage inner) : IFileStorage
    {
        public Exception? SaveFailure { get; set; }
        public int SaveCalls { get; private set; }
        public int ExistsCalls { get; private set; }
        public string? LastKey { get; private set; }
        public string? LastContentType { get; private set; }
        public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default)
        {
            SaveCalls++;
            LastKey = key;
            LastContentType = contentType;
            if (SaveFailure is not null) throw SaveFailure;
            await inner.SaveAsync(key, content, contentType, ct);
        }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default)
        {
            ExistsCalls++;
            return inner.ExistsAsync(key, ct);
        }
        public Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken ct = default) =>
            inner.GetTemporaryUrlAsync(key, lifetime, ct);
    }

    public sealed class RecordingJobs : IBackgroundJobClient
    {
        public ConcurrentQueue<Job> Jobs { get; } = new();
        public ConcurrentQueue<IState> States { get; } = new();
        public string Create(Job job, IState state) { Jobs.Enqueue(job); States.Enqueue(state); return Guid.NewGuid().ToString(); }
        public bool ChangeState(string jobId, IState state, string expectedState) => throw new NotSupportedException();
    }

    [InboxHandlerKey("tests.files-ready.handler")]
    public sealed class ReadyReceiver : IEventHandler<FileReadyEvent>
    {
        private readonly ConcurrentDictionary<Guid, FileReadyEvent> _events = new();
        public IEnumerable<FileReadyEvent> Events => _events.Values;
        public Task HandleAsync(FileReadyEvent domainEvent, CancellationToken ct)
        {
            _events.TryAdd(domainEvent.FileId, domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class GenerationLogs : ILoggerProvider
    {
        public ConcurrentQueue<(string Text, Exception? Error)> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(this, categoryName);
        public ILogger<GenerateFileJob> JobLogger => new CaptureLogger(this, typeof(GenerateFileJob).FullName!);
        public void Dispose() { }
        private sealed class CaptureLogger(GenerationLogs owner, string category) : ILogger<GenerateFileJob>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category.StartsWith("ModularMonolith.Modules.Files", StringComparison.Ordinal))
                    owner.Entries.Enqueue((formatter(state, exception), exception));
            }
        }
    }
}
