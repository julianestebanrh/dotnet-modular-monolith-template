using System.Text.Json;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

/// <summary>
/// Handles ItemPublicationStartedEvent — the first step of the Item Publication saga.
/// Creates (or reuses) a SagaInstance and queues NotifyItemUnderReviewEvent to the saga outbox
/// so ProcessSagaOutboxJob dispatches it to the Notifications module.
///
/// Dispatched by ProcessOutboxMessagesJob (the started event comes from the Example module outbox).
/// </summary>
#pragma warning disable CA1711
[InboxHandlerKey("example.item-publication-started.saga")]
public sealed class ItemPublicationStartedSagaHandler(
    ISagaService sagaService,
    TimeProvider timeProvider) : ISagaHandler<ItemPublicationStartedEvent>
#pragma warning restore CA1711
{
    private const string SagaType = "example.item-publication";

    public async Task HandleAsync(ItemPublicationStartedEvent @event, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var sagaData = JsonSerializer.Serialize(new
        {
            @event.ItemId,
            @event.UserId,
            @event.UserEmail
        });

        var saga = await sagaService.GetOrCreateAsync(
            sagaType: SagaType,
            correlationId: @event.ItemId,
            firstStep: "AwaitingEmail",
            data: sagaData,
            deadlineUtc: utcNow.AddMinutes(5),
            utcNow: utcNow,
            ct: ct);

        saga.AdvanceTo("AwaitingEmail", sagaData, utcNow);

        await sagaService.SaveAsync(
            saga,
            new NotifyItemUnderReviewEvent(@event.ItemId, @event.UserId, @event.UserEmail),
            ct);
    }
}
