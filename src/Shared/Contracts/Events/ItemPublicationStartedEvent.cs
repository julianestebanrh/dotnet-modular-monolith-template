using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by the Example module when an item publication is requested.
/// Starts the ItemPublicationSaga.
/// Carries UserEmail so the saga can forward it to NotifyItemUnderReviewEvent
/// without a cross-module user lookup inside Notifications.
/// </summary>
[EventTypeName("example.item-publication-started")]
public sealed record ItemPublicationStartedEvent(
    Guid ItemId,
    Guid UserId,
    string UserEmail);
