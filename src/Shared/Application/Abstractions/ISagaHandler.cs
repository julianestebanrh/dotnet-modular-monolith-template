namespace ModularMonolith.Shared.Application.Abstractions;

/// <summary>
/// Marker interface for saga handlers. Inherits HandleAsync from IEventHandler&lt;TEvent&gt;.
/// Concrete implementations are dispatched by ProcessSagaOutboxJob (for saga step events)
/// and by ProcessOutboxMessagesJob (for the saga-START event coming from a module outbox).
/// The existing dispatcher resolves IEventHandler&lt;TEvent&gt; — Scrutor's AsImplementedInterfaces
/// walks the full chain so ISagaHandler&lt;T&gt; implementors are registered under IEventHandler&lt;T&gt;.
/// </summary>
#pragma warning disable CA1711
public interface ISagaHandler<TEvent> : IEventHandler<TEvent>
#pragma warning restore CA1711
{
}
