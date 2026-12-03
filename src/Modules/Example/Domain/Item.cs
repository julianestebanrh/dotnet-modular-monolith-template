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
}
