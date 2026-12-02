namespace ModularMonolith.Shared.Infrastructure.Outbox;

public static class OutboxContextExtensions
{
    /// <summary>
    /// Stages a Contracts event in the context's Outbox. The row is written by the next
    /// <c>SaveChangesAsync</c>, in the same transaction as the aggregate changes.
    /// </summary>
    public static void Enqueue<TEvent>(this IOutboxContext context, TEvent @event, DateTime utcNow)
        where TEvent : notnull =>
        context.OutboxMessages.Add(OutboxMessage.Create(@event, utcNow));
}
