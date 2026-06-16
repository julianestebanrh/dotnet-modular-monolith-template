using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Hangfire recurring job that dispatches saga step events from saga.saga_outbox_messages.
/// Mirrors ProcessOutboxMessagesJob but reads ONLY from the saga schema — does NOT touch
/// shared.outbox_messages and does NOT invoke ProcessOutboxMessagesJob (SC-08 isolation).
///
/// Uses FOR UPDATE SKIP LOCKED for multi-instance safety.
/// Uses IInboxService for at-most-once delivery (SC-10).
/// Dead-letters messages after MaxRetries=3 failures (SC-09).
/// </summary>
public sealed partial class ProcessSagaOutboxJob(
    IServiceScopeFactory scopeFactory,
    ILogger<ProcessSagaOutboxJob> logger)
{
    private const int BatchSize = 20;
    private const int MaxRetries = 3;

    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
        var inbox = scope.ServiceProvider.GetRequiredService<IInboxService>();

        var messages = await FetchBatchAsync(db);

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
                var handler = scope.ServiceProvider.GetService(handlerType);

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

    private static async Task<List<SagaOutboxMessage>> FetchBatchAsync(SagaModuleDbContext db)
    {
#pragma warning disable EF1002 // FromSqlRaw: table name is a compile-time constant, not user input
        return await db.SagaOutboxMessages
            .FromSqlRaw($"""
                SELECT * FROM saga.saga_outbox_messages
                WHERE processed_on_utc IS NULL
                ORDER BY occurred_on_utc
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync();
#pragma warning restore EF1002
    }

    /// <summary>
    /// Resolves the CLR type for a stored saga outbox message type string.
    /// Resolution order:
    ///   1. Scan loaded assemblies for [EventTypeName(name)] — handles stable alias format.
    ///   2. Type.GetType — backward compat for messages stored as AssemblyQualifiedName.
    /// This is a copy of the same logic in ProcessOutboxMessagesJob — intentionally duplicated
    /// to keep the two jobs independent without extracting a shared helper into a third location.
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

    [LoggerMessage(Level = LogLevel.Debug, Message = "Inbox hit — skipping saga outbox message {Id} for handler {HandlerKey}")]
    private static partial void LogInboxHit(ILogger logger, Guid id, string handlerKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not resolve type {Type} for saga outbox message {Id}")]
    private static partial void LogTypeNotFound(ILogger logger, string type, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not deserialize saga outbox message {Id}")]
    private static partial void LogDeserializationFailed(ILogger logger, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Saga outbox message {Id} dead-lettered after {MaxRetries} retries")]
    private static partial void LogDeadLettered(ILogger logger, Exception ex, Guid id, int maxRetries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saga outbox message {Id} failed (attempt {Attempt}/{MaxRetries})")]
    private static partial void LogRetryWarning(ILogger logger, Exception ex, Guid id, int attempt, int maxRetries);
}
