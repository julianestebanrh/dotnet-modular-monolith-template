using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

/// <summary>
/// Saga definition for the Item Publication saga.
/// Registered as ISagaDefinition (Singleton) so SagaTimeoutJob can resolve the compensation
/// event factory without knowing the concrete saga type at compile time.
/// </summary>
[SagaTypeName("example.item-publication")]
public sealed class ItemPublicationSagaDefinition : ISagaDefinition
{
    public string SagaType => "example.item-publication";

    public object BuildCompensationEvent(SagaInstance saga)
        => new ItemPublicationCancelledEvent(saga.CorrelationId);
}
