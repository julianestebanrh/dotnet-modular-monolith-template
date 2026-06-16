namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Provides saga-type metadata and the compensation event factory for a specific saga.
/// Implementations are registered as ISagaDefinition in DI (Singleton) and resolved
/// by SagaTimeoutJob to obtain the compensation event when a saga times out.
/// Convention: decorate with [SagaTypeName("module.noun")].
/// </summary>
public interface ISagaDefinition
{
    /// <summary>Stable saga type alias, e.g. "example.item-publication".</summary>
    string SagaType { get; }

    /// <summary>
    /// Builds the compensation event for the given saga instance.
    /// Called by SagaTimeoutJob when deadline_utc is exceeded.
    /// Return type is object — SagaService queues it via SagaOutboxMessage.Create.
    /// </summary>
    object BuildCompensationEvent(SagaInstance saga);
}
