using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Hangfire recurring job. Registered as Transient — Hangfire creates a new instance per execution.
/// Uses IServiceScopeFactory to create a scoped DI scope per execution cycle.
/// FOR UPDATE SKIP LOCKED ensures multi-instance safety without serializing all processing.
///
/// CRITICAL: resolves contexts via GetServices&lt;IOutboxContext&gt;() — NOT GetServices&lt;BaseModuleDbContext&gt;().
/// This allows Identity (which inherits IdentityDbContext, not BaseModuleDbContext) to participate.
/// See CLAUDE.md Section 1.
/// </summary>
public sealed partial class ProcessOutboxMessagesJob(
    IServiceScopeFactory scopeFactory,
    ILogger<ProcessOutboxMessagesJob> logger)
{
    private const int BatchSize = 20;
    private const int MaxRetries = 3;

    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var contexts = scope.ServiceProvider.GetServices<IOutboxContext>();

        foreach (var db in contexts)
            await ProcessContextAsync(scope.ServiceProvider, db);
    }

    private async Task ProcessContextAsync(IServiceProvider services, IOutboxContext db)
    {
        var messages = await FetchBatchAsync(db);

        foreach (var message in messages)
        {
            try
            {
                var type = Type.GetType(message.Type);
                if (type is null)
                {
                    LogTypeNotFound(logger, message.Type, message.Id);
                    message.Error = $"Type not found: {message.Type}";
                    message.ProcessedOnUtc = DateTime.UtcNow;
                    continue;
                }

                var domainEvent = JsonSerializer.Deserialize(message.Content, type);
                if (domainEvent is null)
                {
                    LogDeserializationFailed(logger, message.Id);
                    message.Error = "Deserialization returned null";
                    message.ProcessedOnUtc = DateTime.UtcNow;
                    continue;
                }

                var handlerType = typeof(IEventHandler<>).MakeGenericType(type);
                var handler = services.GetService(handlerType);

                if (handler is not null)
                {
                    var handleMethod = handler.GetType().GetMethod("HandleAsync")!;
                    await (Task)handleMethod.Invoke(handler, [domainEvent, CancellationToken.None])!;
                }

                message.ProcessedOnUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                message.RetryCount++;
                message.Error = ex.ToString();

                if (message.RetryCount >= MaxRetries)
                {
                    message.ProcessedOnUtc = DateTime.UtcNow;
                    LogDeadLettered(logger, ex, message.Id, MaxRetries);
                }
                else
                {
                    LogRetryWarning(logger, ex, message.Id, message.RetryCount, MaxRetries);
                }
            }
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<List<OutboxMessage>> FetchBatchAsync(IOutboxContext db)
    {
        // Cast is safe — all IOutboxContext implementations are DbContext subclasses
        var dbContext = (DbContext)db;
        var entityType = dbContext.Model.FindEntityType(typeof(OutboxMessage))!;
        var schema = entityType.GetSchema() ?? dbContext.Model.GetDefaultSchema();
        var qualifiedTable = schema is not null
            ? $"\"{schema}\".\"outbox_messages\""
            : "\"outbox_messages\"";

        // FromSql with FormattableString is safe here — qualifiedTable is derived from EF model metadata,
        // not from user input. BatchSize is a compile-time constant.
#pragma warning disable EF1002 // FromSqlRaw: qualifiedTable comes from EF model metadata, not user input
        return await db.OutboxMessages
            .FromSqlRaw($"""
                SELECT * FROM {qualifiedTable}
                WHERE processed_on_utc IS NULL
                ORDER BY occurred_on_utc
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync();
#pragma warning restore EF1002
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not resolve type {Type} for outbox message {Id}")]
    private static partial void LogTypeNotFound(ILogger logger, string type, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not deserialize outbox message {Id}")]
    private static partial void LogDeserializationFailed(ILogger logger, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox message {Id} dead-lettered after {MaxRetries} retries")]
    private static partial void LogDeadLettered(ILogger logger, Exception ex, Guid id, int maxRetries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {Id} failed (attempt {Attempt}/{MaxRetries})")]
    private static partial void LogRetryWarning(ILogger logger, Exception ex, Guid id, int attempt, int maxRetries);
}
