using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Hangfire recurring job. Registered as Transient — Hangfire creates a new instance per execution.
/// Uses IServiceScopeFactory to create a scoped DI scope per execution cycle.
/// FOR UPDATE SKIP LOCKED ensures multi-instance safety without serializing all processing.
///
/// CRITICAL: resolves contexts via GetServices&lt;IOutboxContext&gt;() — NOT GetServices&lt;BaseModuleDbContext&gt;().
/// This allows Identity (which inherits IdentityDbContext, not BaseModuleDbContext) to participate.
/// See CLAUDE.md Section 1.
///
/// Inbox check makes dispatch effectively-once: (MessageId, HandlerType) composite key prevents
/// re-execution when the job retries. Handlers must still be idempotent for the slim window
/// between handler success and MarkProcessedAsync (a crash there causes a single re-run).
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
        var inbox = services.GetRequiredService<IInboxService>();

        foreach (var message in messages)
        {
            try
            {
                var type = ResolveEventType(message.Type);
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

                if (handler is IEventHandler baseHandler)
                {
                    var handlerKey = handler.GetType().GetCustomAttribute<InboxHandlerKeyAttribute>()?.Key
                        ?? handler.GetType().FullName!;

                    if (await inbox.IsProcessedAsync(message.Id, handlerKey))
                    {
                        LogInboxHit(logger, message.Id, handlerKey);
                        message.ProcessedOnUtc = DateTime.UtcNow;
                        continue;
                    }

                    await baseHandler.HandleAsync(domainEvent, CancellationToken.None);
                    await inbox.MarkProcessedAsync(message.Id, handlerKey, DateTime.UtcNow);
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

    /// <summary>
    /// Resolves the CLR type for a stored outbox message type string.
    /// Resolution order:
    ///   1. Scan loaded assemblies for [EventTypeName(name)] — handles stable alias format.
    ///   2. Type.GetType — backward compat for messages stored as AssemblyQualifiedName.
    /// </summary>
    private static Type? ResolveEventType(string typeName)
    {
        var byAlias = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a =>
            {
                try { return a.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { return ex.Types.OfType<Type>(); }
            })
            .FirstOrDefault(t => t.GetCustomAttribute<EventTypeNameAttribute>()?.Name == typeName);

        return byAlias ?? Type.GetType(typeName);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Inbox hit — skipping outbox message {Id} for handler {HandlerKey}")]
    private static partial void LogInboxHit(ILogger logger, Guid id, string handlerKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not resolve type {Type} for outbox message {Id}")]
    private static partial void LogTypeNotFound(ILogger logger, string type, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not deserialize outbox message {Id}")]
    private static partial void LogDeserializationFailed(ILogger logger, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox message {Id} dead-lettered after {MaxRetries} retries")]
    private static partial void LogDeadLettered(ILogger logger, Exception ex, Guid id, int maxRetries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {Id} failed (attempt {Attempt}/{MaxRetries})")]
    private static partial void LogRetryWarning(ILogger logger, Exception ex, Guid id, int attempt, int maxRetries);
}
