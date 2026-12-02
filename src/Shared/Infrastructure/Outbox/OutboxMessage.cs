using System.Reflection;
using System.Text.Json;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

public sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public DateTime OccurredOnUtc { get; init; }
    public DateTime? ProcessedOnUtc { get; set; }
    public string? Error { get; set; }
    public int RetryCount { get; set; }

    /// <summary>
    /// Lease taken by a processor when it claims the message. A live lease hides the message from other
    /// processors; it is cleared when the pass ends and simply expires if the processor dies mid-pass.
    /// After a failed attempt it holds the retry backoff: the message is not claimed again before it.
    /// </summary>
    public DateTime? LockedUntilUtc { get; set; }

    /// <summary>
    /// Set when the message exhausts its retries or can never be delivered (unknown type, empty payload).
    /// A dead-lettered message also has <see cref="ProcessedOnUtc"/> set, so the processor ignores it until an
    /// operator replays it through the administration endpoints.
    /// </summary>
    public DateTime? DeadLetteredOnUtc { get; set; }

    public static OutboxMessage Create<TEvent>(TEvent @event, DateTime utcNow) where TEvent : notnull
    {
        var type = typeof(TEvent);
        var typeName = type.GetCustomAttribute<EventTypeNameAttribute>()?.Name
            ?? type.AssemblyQualifiedName
            ?? type.FullName!;

        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = typeName,
            Content = JsonSerializer.Serialize(@event),
            OccurredOnUtc = utcNow
        };
    }
}
