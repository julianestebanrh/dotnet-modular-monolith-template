using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Queued by the saga to instruct the Notifications module to send an "under review" email.
/// Carries UserEmail to avoid a cross-module user lookup inside Notifications.
/// Dispatched via saga.saga_outbox_messages by ProcessSagaOutboxJob.
/// </summary>
[EventTypeName("notifications.item-under-review")]
public sealed record NotifyItemUnderReviewEvent(
    Guid ItemId,
    Guid UserId,
    string UserEmail);
