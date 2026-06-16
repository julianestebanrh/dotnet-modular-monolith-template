using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Notifications.EventHandlers;

/// <summary>
/// Handles NotifyItemUnderReviewEvent — dispatched by ProcessSagaOutboxJob.
/// Sends the "item under review" email and then emits ItemPublicationEmailSentEvent
/// to the Notifications module outbox so ProcessOutboxMessagesJob picks it up
/// and dispatches it to ItemPublicationEmailSentSagaHandler in Example.
/// </summary>
#pragma warning disable CA1711
[InboxHandlerKey("notifications.item-under-review.handler")]
public sealed class NotifyItemUnderReviewEventHandler(
    IEmailSender emailSender,
    NotificationsModuleDbContext db,
    TimeProvider timeProvider) : IEventHandler<NotifyItemUnderReviewEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Your item is under review";

    public async Task HandleAsync(NotifyItemUnderReviewEvent @event, CancellationToken ct)
    {
        var body = $"Item {@event.ItemId} has been submitted for publication and is now under review. " +
                   "You will be notified once it has been approved.";

        await emailSender.SendAsync(@event.UserEmail, Subject, body, ct);

        // Emit ItemPublicationEmailSentEvent to the Notifications outbox so
        // ProcessOutboxMessagesJob dispatches it to ItemPublicationEmailSentSagaHandler (Example module).
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        db.OutboxMessages.Add(OutboxMessage.Create(
            new ItemPublicationEmailSentEvent(@event.ItemId), utcNow));

        await db.SaveChangesAsync(ct);
    }
}
