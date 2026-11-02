using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Hangfire recurring job. Registered as Transient — Hangfire creates a new instance per execution.
/// Uses IServiceScopeFactory for the job scope and a separate scope per handler execution.
/// Handlers persist their own work; they do not share the job's contexts or change trackers.
/// Dispatch is ordered by stable Inbox key (ordinal), but handlers must not depend on that order.
/// FOR UPDATE SKIP LOCKED ensures multi-instance safety without serializing all processing.
///
/// CRITICAL: resolves contexts via GetServices&lt;IOutboxContext&gt;() — NOT GetServices&lt;BaseModuleDbContext&gt;().
/// This allows Identity (which inherits IdentityDbContext, not BaseModuleDbContext) to participate.
/// See CLAUDE.md Section 1.
///
/// Delivery is at-least-once: the (MessageId, HandlerType) composite key prevents
/// re-execution when the job retries. Handlers must still be idempotent for the slim window
/// between handler success and MarkProcessedAsync (a crash there permits redelivery).
/// </summary>
public sealed partial class ProcessOutboxMessagesJob(
    IServiceScopeFactory scopeFactory,
    ILogger<ProcessOutboxMessagesJob> logger,
    OutboxPayloadProtector protector,
    ModularMonolithMetrics metrics,
    TimeProvider timeProvider,
    IHostApplicationLifetime? lifetime = null)
{
    private const int BatchSize = 20;
    private const int MaxRetries = 3;

    // Long enough for a batch of slow handlers (SMTP), short enough that a crashed processor's messages recover.
    private static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(5);

    // Retain the stored parameterless signature for jobs queued before the recurring registration updates.
    public Task Execute() => Execute(lifetime?.ApplicationStopping ?? CancellationToken.None);

    // Hangfire replaces this argument with its server/job shutdown token at execution time.
    public async Task Execute(CancellationToken shutdownToken)
    {
        if (shutdownToken.IsCancellationRequested) return;

        await using var scope = scopeFactory.CreateAsyncScope();
        var contexts = scope.ServiceProvider.GetServices<IOutboxContext>();

        foreach (var db in contexts)
        {
            if (shutdownToken.IsCancellationRequested) break;
            await ProcessContextAsync(scope.ServiceProvider, db, shutdownToken);
        }
    }

    private async Task ProcessContextAsync(IServiceProvider services, IOutboxContext db, CancellationToken shutdownToken)
    {
        if (shutdownToken.IsCancellationRequested) return;
        var startedAt = timeProvider.GetTimestamp();
        var contextName = ContextName((DbContext)db);
        var tally = new PassTally();
        var messages = await ClaimBatchAsync(db, timeProvider.GetUtcNow().UtcDateTime);

        var remaining = messages.Count;
        foreach (var message in messages)
        {
            // Finish the entire current message (all consumers, Inbox and bookkeeping) before stopping.
            // Never pass shutdown cancellation to a handler, claim, or save: side effects may have succeeded.
            if (shutdownToken.IsCancellationRequested) break;
            remaining--;
            try
            {
                var type = OutboxEventTypeResolver.Resolve(message.Type);
                if (type is null)
                {
                    LogTypeNotFound(logger, message.Type, message.Id);
                    message.Error = $"Type not found: {message.Type}";
                    message.ProcessedOnUtc = timeProvider.GetUtcNow().UtcDateTime;
                    tally.DeadLettered++;
                    continue;
                }

                var domainEvent = JsonSerializer.Deserialize(protector.Unprotect(message.Type, message.Content), type);
                if (domainEvent is null)
                {
                    LogDeserializationFailed(logger, message.Id);
                    message.Error = "Deserialization returned null";
                    message.ProcessedOnUtc = timeProvider.GetUtcNow().UtcDateTime;
                    tally.DeadLettered++;
                    continue;
                }

                var handlerType = typeof(IEventHandler<>).MakeGenericType(type);
                var handlers = services.GetServices(handlerType)
                    .OfType<IEventHandler>()
                    .Select(handler => (
                        Type: handler.GetType(),
                        Key: handler.GetType().GetCustomAttribute<InboxHandlerKeyAttribute>()?.Key
                            ?? handler.GetType().FullName!))
                    .OrderBy(handler => handler.Key, StringComparer.Ordinal)
                    .ToList();

                // Validate the whole set before dispatch: a shared key would silently suppress delivery.
                if (handlers.Select(handler => handler.Key).Distinct(StringComparer.Ordinal).Count() != handlers.Count)
                {
                    LogDuplicateHandlerKeys(logger, message.Id);
                    RecordFailure(message, "Duplicate handler keys", tally);
                    continue;
                }

                var failures = new List<string>();
                foreach (var handler in handlers)
                {
                    try
                    {
                        await using var handlerScope = scopeFactory.CreateAsyncScope();
                        // Inbox uses immediate SQL inserts, so marks survive scope disposal without
                        // saving a handler's pending EF changes or sharing the job's change tracker.
                        var inbox = handlerScope.ServiceProvider.GetRequiredService<IInboxService>();
                        if (await inbox.IsProcessedAsync(message.Id, handler.Key, CancellationToken.None))
                        {
                            LogInboxHit(logger, message.Id, handler.Key);
                            continue;
                        }

                        // Registrations need not expose concrete types; resolve the same implementation
                        // from the enumerable in this new scope, never execute the discovery instance.
                        var scopedHandler = handlerScope.ServiceProvider.GetServices(handlerType)
                            .OfType<IEventHandler>()
                            .Single(candidate => candidate.GetType() == handler.Type);
                        await scopedHandler.HandleAsync(domainEvent, CancellationToken.None);
                        await inbox.MarkProcessedAsync(message.Id, handler.Key, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        failures.Add(ex.GetType().Name);
                        LogHandlerFailure(logger, ex, message.Id, handler.Key);
                    }
                }

                if (failures.Count == 0)
                {
                    message.ProcessedOnUtc = timeProvider.GetUtcNow().UtcDateTime;
                    tally.Processed++;
                }
                else
                {
                    RecordFailure(message,
                        $"{failures.Count} of {handlers.Count} handlers failed: {string.Join(", ", failures.Distinct(StringComparer.Ordinal))}",
                        tally);
                }
            }
            catch (Exception ex)
            {
                RecordFailure(message, ex.GetType().Name, tally, ex);
            }
            finally
            {
                if (message.ProcessedOnUtc is not null)
                    ((DbContext)db).Entry(message).Property(nameof(OutboxMessage.Content)).CurrentValue =
                        protector.Redact(message.Type, message.Content);
            }
        }

        // End of the pass: processed messages are done and failed ones become eligible for the next retry pass.
        // The column is marked modified explicitly: when the entity was already tracked, the claim did not
        // refresh its in-memory lease, so a plain null assignment would not be detected as a change.
        foreach (var message in messages)
        {
            message.LockedUntilUtc = null;
            ((DbContext)db).Entry(message).Property(nameof(OutboxMessage.LockedUntilUtc)).IsModified = true;
        }

        await db.SaveChangesAsync(CancellationToken.None);

        if (remaining > 0 && shutdownToken.IsCancellationRequested)
            LogShutdown(logger, remaining);

        // Counted only once the outcomes are persisted, so a failed save that redelivers the batch is not double counted.
        for (var i = 0; i < tally.Processed; i++) metrics.RecordOutboxMessageProcessed(contextName);
        for (var i = 0; i < tally.Retried; i++) metrics.RecordOutboxMessageRetried(contextName);
        for (var i = 0; i < tally.DeadLettered; i++) metrics.RecordOutboxMessageFailed(contextName);
        await PublishBacklogAsync(db, contextName, startedAt);
    }

    // Observability must never break delivery: a failed backlog query is logged and the pass still succeeds.
    private async Task PublishBacklogAsync(IOutboxContext db, string contextName, long startedAt)
    {
        try
        {
            var backlog = await db.OutboxMessages
                .AsNoTracking()
                .Where(message => message.ProcessedOnUtc == null)
                .GroupBy(_ => 1)
                .Select(group => new { Count = group.LongCount(), Oldest = group.Min(message => message.OccurredOnUtc) })
                .SingleOrDefaultAsync();

            metrics.RecordOutboxPass(
                contextName,
                timeProvider.GetElapsedTime(startedAt),
                backlog?.Count ?? 0,
                backlog?.Oldest);
        }
        catch (Exception ex)
        {
            LogBacklogUnavailable(logger, ex, contextName);
        }
    }

    private static string ContextName(DbContext db) =>
        db.Model.FindEntityType(typeof(OutboxMessage))?.GetSchema() ?? db.Model.GetDefaultSchema() ?? "default";

    private sealed class PassTally
    {
        public int Processed { get; set; }
        public int Retried { get; set; }
        public int DeadLettered { get; set; }
    }

    private void RecordFailure(OutboxMessage message, string error, PassTally tally, Exception? exception = null)
    {
        message.RetryCount++;
        message.Error = $"{error} (attempt {message.RetryCount}/{MaxRetries})";

        if (message.RetryCount >= MaxRetries)
        {
            message.ProcessedOnUtc = timeProvider.GetUtcNow().UtcDateTime;
            tally.DeadLettered++;
            LogDeadLettered(logger, exception, message.Id, MaxRetries);
        }
        else
        {
            tally.Retried++;
            LogRetryWarning(logger, exception, message.Id, message.RetryCount, MaxRetries);
        }
    }

    private static async Task<List<OutboxMessage>> ClaimBatchAsync(IOutboxContext db, DateTime utcNow)
    {
        // Cast is safe — all IOutboxContext implementations are DbContext subclasses
        var dbContext = (DbContext)db;
        var entityType = dbContext.Model.FindEntityType(typeof(OutboxMessage))!;
        var schema = entityType.GetSchema() ?? dbContext.Model.GetDefaultSchema();
        var qualifiedTable = schema is not null
            ? $"\"{schema}\".\"outbox_messages\""
            : "\"outbox_messages\"";

        // One statement claims the batch: FOR UPDATE SKIP LOCKED arbitrates concurrent processors inside the
        // statement, and the lease it writes keeps the rows hidden after the statement's locks are released.
        // qualifiedTable comes from EF model metadata, not user input; BatchSize is a compile-time constant.
#pragma warning disable EF1002 // FromSqlRaw: qualifiedTable comes from EF model metadata, not user input
        var claimed = await db.OutboxMessages
            .FromSqlRaw($$"""
                UPDATE {{qualifiedTable}}
                SET locked_until_utc = {1}
                WHERE id IN (
                    SELECT id FROM {{qualifiedTable}}
                    WHERE processed_on_utc IS NULL
                      AND (locked_until_utc IS NULL OR locked_until_utc < {0})
                    ORDER BY occurred_on_utc
                    LIMIT {{BatchSize}}
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """, utcNow, utcNow + ClaimLease)
            .ToListAsync();
#pragma warning restore EF1002

        // RETURNING does not guarantee order; keep FIFO within the batch.
        return claimed.OrderBy(message => message.OccurredOnUtc).ToList();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox pass stopped for shutdown with {Remaining} messages left; leases released")]
    private static partial void LogShutdown(ILogger logger, int remaining);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox backlog metrics unavailable for context {Context}")]
    private static partial void LogBacklogUnavailable(ILogger logger, Exception ex, string context);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Inbox hit — skipping outbox message {Id} for handler {HandlerKey}")]
    private static partial void LogInboxHit(ILogger logger, Guid id, string handlerKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not resolve type {Type} for outbox message {Id}")]
    private static partial void LogTypeNotFound(ILogger logger, string type, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not deserialize outbox message {Id}")]
    private static partial void LogDeserializationFailed(ILogger logger, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox message {Id} failed for handler {HandlerKey}")]
    private static partial void LogHandlerFailure(ILogger logger, Exception ex, Guid id, string handlerKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Duplicate handler keys for outbox message {Id}")]
    private static partial void LogDuplicateHandlerKeys(ILogger logger, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox message {Id} dead-lettered after {MaxRetries} retries")]
    private static partial void LogDeadLettered(ILogger logger, Exception? ex, Guid id, int maxRetries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {Id} failed (attempt {Attempt}/{MaxRetries})")]
    private static partial void LogRetryWarning(ILogger logger, Exception? ex, Guid id, int attempt, int maxRetries);
}
