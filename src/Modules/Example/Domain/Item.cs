using ModularMonolith.Modules.Example.Domain.Enums;
using ModularMonolith.Modules.Example.Domain.Events;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Example.Domain;

public sealed class Item : Entity<ItemId>, IAuditable, IUserOwned
{
    public string Name { get; private set; } = string.Empty;
    public ItemStatus Status { get; private set; }
    public Guid UserId { get; private set; }         // IUserOwned
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? DeletedAt { get; private set; }  // Soft delete marker

    private Item() { } // EF Core materialization

    public static Item Create(string name, Guid userId)
    {
        var item = new Item
        {
            Id = ItemId.New(),
            Name = name,
            UserId = userId,
            Status = ItemStatus.Active
        };

        item.RaiseDomainEvent(new ItemCreatedDomainEvent(item.Id));
        return item;
    }

    public void Delete(DateTime utcNow)
    {
        DeletedAt = utcNow;
        Status = ItemStatus.Deleted;
    }

#if (Saga)
    /// <summary>
    /// Initiates the publication review process. Transitions Active → PendingReview.
    /// The command handler is responsible for writing ItemPublicationStartedEvent to the module outbox.
    /// </summary>
    public void RequestPublication(DateTime utcNow)
    {
        if (Status != ItemStatus.Active)
            throw new InvalidOperationException(
                $"Item '{Id}' cannot request publication from status '{Status}'. Only Active items can be submitted for review.");

        Status = ItemStatus.PendingReview;
        UpdatedAt = utcNow;
    }

    /// <summary>
    /// Publishes the item. Transitions PendingReview → Published.
    /// Called by PublishItemRequestedEventHandler after the saga confirms email delivery.
    /// </summary>
    public void Publish(DateTime utcNow)
    {
        if (Status != ItemStatus.PendingReview)
            throw new InvalidOperationException(
                $"Item '{Id}' cannot be published from status '{Status}'. Only PendingReview items can be published.");

        Status = ItemStatus.Published;
        UpdatedAt = utcNow;
    }

    /// <summary>
    /// Compensates the publication — rolls back PendingReview → Active.
    /// Called by ItemPublicationCancelledEventHandler when the saga times out or the notification fails.
    /// </summary>
    public void RollbackToDraft(DateTime utcNow)
    {
        if (Status != ItemStatus.PendingReview)
            throw new InvalidOperationException(
                $"Item '{Id}' cannot be rolled back from status '{Status}'. Only PendingReview items can be rolled back.");

        Status = ItemStatus.Active;
        UpdatedAt = utcNow;
    }
#endif
}
