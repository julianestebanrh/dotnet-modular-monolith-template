using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

/// <summary>
/// Handles PublishItemRequestedEvent — the final step of the Item Publication saga forward path.
/// Loads the item without UserIsolation filter (the event handler has no user context),
/// calls Item.Publish(), and completes the saga.
///
/// Dispatched by ProcessSagaOutboxJob (the event comes from the saga outbox, not the module outbox).
/// </summary>
#pragma warning disable CA1711
[InboxHandlerKey("example.item-publish-requested.handler")]
public sealed class PublishItemRequestedEventHandler(
    ExampleModuleDbContext dbContext,
    ISagaService sagaService,
    TimeProvider timeProvider) : IEventHandler<PublishItemRequestedEvent>
#pragma warning restore CA1711
{
    private const string SagaType = "example.item-publication";

    public async Task HandleAsync(PublishItemRequestedEvent @event, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // Bypass UserIsolation filter — this handler runs without a user context
        var item = await dbContext.Items
            .IgnoreQueryFilters(["UserIsolation"])
            .FirstOrDefaultAsync(i => i.Id == new ItemId(@event.ItemId), ct);

        if (item is null)
            return;

        item.Publish(utcNow);
        await dbContext.SaveChangesAsync(ct);

        var saga = await sagaService.FindAsync(SagaType, @event.ItemId, ct);
        if (saga is null)
            return;

        saga.Complete(utcNow);
        await sagaService.SaveAsync(saga, ct);
    }
}
