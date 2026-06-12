namespace ModularMonolith.Shared.Application.Abstractions;

/// <summary>
/// Event handler contract. Modules register implementations for each Contracts event they consume.
/// ProcessOutboxMessagesJob resolves handlers via IServiceProvider and dispatches deserialized events.
/// </summary>
#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler — it IS a handler for events dispatched from the Outbox
public interface IEventHandler<TEvent>
#pragma warning restore CA1711
{
    Task HandleAsync(TEvent domainEvent, CancellationToken ct);
}
