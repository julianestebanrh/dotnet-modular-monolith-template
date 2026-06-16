using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Queued by the saga to instruct the Example module to mark an item as Published.
/// Dispatched via saga.saga_outbox_messages by ProcessSagaOutboxJob.
/// </summary>
[EventTypeName("example.item-publish-requested")]
public sealed record PublishItemRequestedEvent(
    Guid ItemId);
