using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Cross-module event raised by the Example module when an Item is created.
/// Demonstrates the full Outbox loop: domain event → interceptor → Outbox → IEventHandler.
/// Excluded from generated output when --ExampleModule false.
/// </summary>
[EventTypeName("example.item-created")]
public sealed record ExampleItemCreatedEvent(
    Guid ItemId,
    string Name,
    Guid UserId);
