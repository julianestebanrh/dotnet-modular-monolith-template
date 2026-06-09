using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Example.Domain.Events;

/// <summary>
/// Internal domain event raised when an Item is created.
/// NOT a cross-module contract event — stays inside the Example module.
/// The cross-module event is ExampleItemCreatedEvent in Shared.Contracts.
/// </summary>
internal sealed record ItemCreatedDomainEvent(ItemId ItemId) : IDomainEvent;
