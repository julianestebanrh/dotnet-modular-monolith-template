using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Modules.Example.Domain.Enums;
using ModularMonolith.Modules.Example.Domain.Events;

namespace ModularMonolith.UnitTests.Example;

public sealed class ItemTests
{
    [Fact]
    public void Create_WithValidName_SetsPropertiesAndRaisesDomainEvent()
    {
        // Arrange
        var userId = Guid.NewGuid();
        const string name = "My Item";

        // Act
        var item = Item.Create(name, userId);

        // Assert
        item.Name.Should().Be(name);
        item.UserId.Should().Be(userId);
        item.Status.Should().Be(ItemStatus.Active);
        item.DeletedAt.Should().BeNull();

        var domainEvents = item.DomainEvents;
        domainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<ItemCreatedDomainEvent>();
    }

    [Fact]
    public void Delete_SetsDeletedAt()
    {
        var utcNow = new DateTime(2024, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var item = Item.Create("To Delete", Guid.NewGuid());
        item.ClearDomainEvents();

        item.Delete(utcNow);

        item.DeletedAt.Should().Be(utcNow);
        item.Status.Should().Be(ItemStatus.Deleted);
    }

    [Fact]
    public void Create_WithEmptyName_ShouldStillCreate()
    {
        // Domain does not validate — FluentValidation in the command handler does.
        // This verifies domain remains free of validation logic.
        var item = Item.Create(string.Empty, Guid.NewGuid());

        item.Name.Should().BeEmpty();
        item.Status.Should().Be(ItemStatus.Active);
    }
}
