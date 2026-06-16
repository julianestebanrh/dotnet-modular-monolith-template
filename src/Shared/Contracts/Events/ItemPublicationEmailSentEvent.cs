using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by the Notifications module after the "item under review" email is sent.
/// Advances the ItemPublicationSaga from step=AwaitingEmail to step=Publishing.
/// Written to the Notifications module outbox and dispatched by ProcessOutboxMessagesJob.
/// </summary>
[EventTypeName("notifications.item-publication-email-sent")]
public sealed record ItemPublicationEmailSentEvent(
    Guid ItemId);
