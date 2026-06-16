using System.Reflection;
using System.Text.Json;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Infrastructure entity that mirrors OutboxMessage but lives in the saga schema.
/// Committed in the SAME transaction as SagaInstance via SagaModuleDbContext.SaveChangesAsync —
/// guaranteeing atomic state advancement + event emission (SC-06).
/// NOT picked up by ProcessOutboxMessagesJob — dispatched only by ProcessSagaOutboxJob.
/// </summary>
public sealed class SagaOutboxMessage
{
    private SagaOutboxMessage() { } // For EF Core

    public Guid Id { get; private set; }
    public Guid SagaId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public DateTime OccurredOnUtc { get; private set; }
    public DateTime? ProcessedOnUtc { get; set; }
    public string? Error { get; set; }
    public int RetryCount { get; set; }

    public static SagaOutboxMessage Create<TEvent>(Guid sagaId, TEvent @event, DateTime utcNow)
        where TEvent : notnull
    {
        var type = typeof(TEvent);
        var typeName = type.GetCustomAttribute<EventTypeNameAttribute>()?.Name
            ?? type.AssemblyQualifiedName
            ?? type.FullName!;

        return new SagaOutboxMessage
        {
            Id = Guid.NewGuid(),
            SagaId = sagaId,
            Type = typeName,
            Content = JsonSerializer.Serialize(@event),
            OccurredOnUtc = utcNow
        };
    }
}
