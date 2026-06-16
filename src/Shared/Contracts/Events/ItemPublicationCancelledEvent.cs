using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Compensation event raised when the ItemPublicationSaga times out or fails.
/// Handled by Example module to roll the Item back from PendingReview to Draft.
/// Dispatched via saga.saga_outbox_messages by ProcessSagaOutboxJob.
/// </summary>
[EventTypeName("example.item-publication-cancelled")]
public sealed record ItemPublicationCancelledEvent(
    Guid ItemId);
