using System.Security.Cryptography;
using Hangfire;
using Hangfire.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Domain.ValueObjects;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Files.Jobs;

/// <summary>
/// Durable heavy work, activated by Hangfire as Transient. Only the file id is serialized.
/// Each execution owns a fresh scope and uses xmin to claim work before rendering or storing.
/// Transient failures release the claim to Failed without a terminal event, so retries need not
/// wait for the lease. Shutdown leaves Processing untouched; abandoned work is reclaimed by lease.
/// </summary>
public sealed partial class GenerateFileJob(IServiceScopeFactory scopeFactory, ILogger<GenerateFileJob> logger)
{
    [AutomaticRetry(Attempts = 3, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    public async Task ExecuteAsync(Guid fileId, PerformContext? context)
    {
        var ct = context?.CancellationToken.ShutdownToken ?? CancellationToken.None;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await GenerateAsync(scope.ServiceProvider, fileId,
                GenerationFailure.IsFinalAttempt(context?.GetJobParameter<int>("RetryCount", allowStale: true) ?? 0), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (DbUpdateConcurrencyException) { /* Another lease owner won; never retry the losing completion. */ }
        catch (FileGenerationRetryException) { throw; }
        catch (Exception error)
        {
            // Hangfire also logs/persists thrown exceptions. Never hand it an unsafe provider exception.
            LogFailure(logger, fileId, error.GetType().Name);
            throw new FileGenerationRetryException(FileRecord.GenerationFailed);
        }
    }

    private async Task GenerateAsync(IServiceProvider services, Guid fileId, bool finalAttempt, CancellationToken ct)
    {
        var db = services.GetRequiredService<FilesModuleDbContext>();
        var clock = services.GetRequiredService<TimeProvider>();
        var storage = services.GetRequiredService<IFileStorage>();
        var provider = services.GetRequiredService<IConfiguration>()["Storage:Provider"]!;
        var lease = TimeSpan.FromMinutes(services.GetRequiredService<IOptions<FileGenerationOptions>>().Value.ProcessingLeaseMinutes);
        var id = FileId.From(fileId);
        var file = await db.FileRecords.SingleOrDefaultAsync(f => f.Id == id, ct);
        if (file is null)
        {
            LogMissing(logger, fileId);
            return;
        }

        if (file.Status == FileStatus.Ready)
        {
            try
            {
                if (string.Equals(file.StorageProvider, provider, StringComparison.Ordinal) &&
                    file.StorageKey is not null && await storage.ExistsAsync(file.StorageKey, ct))
                    return; // Valid Ready objects are reused without another event.
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                // An unavailable existence probe is not evidence of absence. Classify it, don't render.
                if (file.Regenerate(clock.GetUtcNow().UtcDateTime).IsError) return;
                await db.SaveChangesAsync(ct);
                await FailAsync(db, file, GenerationFailure.Classify(error), error.GetType().Name, clock, finalAttempt, ct);
                return;
            }
            // Regenerate already claims Processing; calling StartProcessing again would reject this claim.
            if (file.Regenerate(clock.GetUtcNow().UtcDateTime).IsError) return;
        }
        else if (file.StartProcessing(clock.GetUtcNow().UtcDateTime, lease).IsError)
        {
            // Another claim is still live. Consuming this execution silently would leave the file in Processing
            // forever if that worker died, so schedule one more attempt for when its lease can be reclaimed.
            ScheduleRecoveryRun(services, file, clock.GetUtcNow().UtcDateTime, lease);
            return;
        }

        await db.SaveChangesAsync(ct); // xmin arbitration must complete BEFORE model lookup/render/storage.
        LogStatus(logger, fileId, FileStatus.Processing);

        GeneratedPdf generated;
        try
        {
            var template = services.GetServices<IPdfTemplate>().SingleOrDefault(t => t.Key == file.TemplateKey);
            if (template is null || !string.Equals(template.OwnerModule, file.OwnerModule, StringComparison.Ordinal))
            {
                await FailAsync(db, file, new(true, FileFailureCategory.TemplateNotFound), null, clock, finalAttempt, ct);
                return;
            }
            var modelProvider = services.GetServices<IPdfModelProvider>().SingleOrDefault(p => p.TemplateKey == file.TemplateKey);
            if (modelProvider is null)
            {
                await FailAsync(db, file, new(true, FileFailureCategory.ModelUnavailable), null, clock, finalAttempt, ct);
                return;
            }
            var result = await modelProvider.GetModelAsync(new(file.OwnerType, file.OwnerId, file.IdempotencyKey), ct);
            if (result.IsError)
            {
                await FailAsync(db, file, new(true, FileFailureCategory.ModelUnavailable), null, clock, finalAttempt, ct);
                return;
            }
            if (result.Value is null || result.Value.GetType() != template.ModelType || template.Version < 1)
            {
                await FailAsync(db, file, new(true, FileFailureCategory.TemplateFailed), null, clock, finalAttempt, ct);
                return;
            }

            var html = services.GetRequiredService<ITemplateRenderer>().Render(
                FormattableString.Invariant($"pdf/{template.Key}@{template.Version}"), template.HtmlSource, TemplateFormat.Html, result.Value);
            await using var pdf = await services.GetRequiredService<IPdfRenderer>()
                .RenderAsync(new(html, template.Assets, template.Page), ct);
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(pdf, ct));
            // One immutable key per attempt: a late writer whose lease expired can never overwrite the object
            // that the winning attempt publishes. The winner's key is the one recorded in the Ready metadata.
            var key = $"files/{fileId:N}/{Guid.NewGuid():N}.pdf";
            pdf.Position = 0;
            await storage.SaveAsync(key, pdf, "application/pdf", ct);
            generated = new(key, pdf.Length, hash, template.Version);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (FileGenerationRetryException) { throw; }
        catch (Exception error)
        {
            await FailAsync(db, file, GenerationFailure.Classify(error), error.GetType().Name, clock, finalAttempt, ct);
            return;
        }

        // State and integration event commit atomically. No owner writes or synchronous callbacks.
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            if (file.RecordTemplateVersion(generated.Version).IsError ||
                file.MarkReady(provider, generated.Key, "application/pdf", generated.Size, generated.Hash, now).IsError)
                throw new InvalidOperationException("Invalid file completion transition.");
            db.Enqueue(new FileReadyEvent(fileId, file.OwnerModule, file.OwnerType,
                file.OwnerId, file.IdempotencyKey, "application/pdf", generated.Size), now);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // The object was uploaded but never published (lost the claim, database failure, shutdown):
            // nothing references it, so remove it instead of leaving an orphan.
            await TryDeleteAsync(storage, generated.Key);
            throw;
        }
        LogStatus(logger, fileId, FileStatus.Ready);
    }

    private static async Task TryDeleteAsync(IFileStorage storage, string key)
    {
        try { await storage.DeleteAsync(key, CancellationToken.None); }
        catch (Exception) { /* Best effort: a failing cleanup must not mask the original failure. */ }
    }

    private static void ScheduleRecoveryRun(IServiceProvider services, FileRecord file, DateTime utcNow, TimeSpan lease)
    {
        // A small margin makes sure the lease is expired by the time the scheduled run claims the file.
        var delay = file.UpdatedAt + lease - utcNow;
        delay = (delay > TimeSpan.Zero ? delay : TimeSpan.Zero) + TimeSpan.FromSeconds(5);
        var id = file.Id.Value;
        services.GetRequiredService<IBackgroundJobClient>()
            .Schedule<GenerateFileJob>(job => job.ExecuteAsync(id, null), delay);
    }

    private async Task FailAsync(FilesModuleDbContext db, FileRecord file, GenerationFailure failure,
        string? exceptionType, TimeProvider clock, bool finalAttempt, CancellationToken ct)
    {
        if (exceptionType is not null) LogFailure(logger, file.Id.Value, exceptionType);
        var now = clock.GetUtcNow().UtcDateTime;
        if (file.MarkFailed(failure.SafeMessage, now).IsError)
            throw new InvalidOperationException("Invalid file failure transition.");
        if (failure.IsPermanent || finalAttempt)
            db.Enqueue(new FileGenerationFailedEvent(file.Id.Value, file.OwnerModule,
                file.OwnerType, file.OwnerId, file.IdempotencyKey, failure.SafeMessage), now);
        await db.SaveChangesAsync(ct);
        LogStatus(logger, file.Id.Value, FileStatus.Failed);
        if (!failure.IsPermanent && !finalAttempt)
            throw new FileGenerationRetryException(failure.SafeMessage);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "File {FileId} transitioned to {Status}")]
    private static partial void LogStatus(ILogger logger, Guid fileId, FileStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File {FileId} generation encountered {ExceptionType}")]
    private static partial void LogFailure(ILogger logger, Guid fileId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File {FileId} was not found for generation")]
    private static partial void LogMissing(ILogger logger, Guid fileId);

    private sealed record GeneratedPdf(string Key, long Size, string Hash, int Version);
}
