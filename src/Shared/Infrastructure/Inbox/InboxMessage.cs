namespace ModularMonolith.Shared.Infrastructure.Inbox;

/// <summary>
/// Records that an outbox message was successfully dispatched to a specific handler.
/// Used to prevent duplicate processing (at-least-once delivery → effectively-once).
/// PK is (MessageId, HandlerType) — same message dispatched to multiple handlers is tracked independently.
/// </summary>
public sealed class InboxMessage
{
    private InboxMessage() { }

    public Guid MessageId { get; private set; }
    public string HandlerType { get; private set; } = string.Empty;
    public DateTime ProcessedAtUtc { get; private set; }

    public static InboxMessage Create(Guid messageId, string handlerType, DateTime processedAtUtc) =>
        new() { MessageId = messageId, HandlerType = handlerType, ProcessedAtUtc = processedAtUtc };
}
