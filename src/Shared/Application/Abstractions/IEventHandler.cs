namespace ModularMonolith.Shared.Application.Abstractions;

// Non-generic base: lets ProcessOutboxMessagesJob cast without reflection.
// The default implementation bridges object → typed TEvent dispatch.
#pragma warning disable CA1711
public interface IEventHandler
#pragma warning restore CA1711
{
    Task HandleAsync(object domainEvent, CancellationToken ct);
}

#pragma warning disable CA1711
public interface IEventHandler<TEvent> : IEventHandler
#pragma warning restore CA1711
{
    Task HandleAsync(TEvent domainEvent, CancellationToken ct);

    Task IEventHandler.HandleAsync(object domainEvent, CancellationToken ct)
        => HandleAsync((TEvent)domainEvent, ct);
}
