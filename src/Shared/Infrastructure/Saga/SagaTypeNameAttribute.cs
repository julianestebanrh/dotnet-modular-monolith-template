namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Declares a stable alias for a saga definition or handler class.
/// Convention: "module.noun" → e.g. "example.item-publication".
/// Applied to ISagaDefinition implementations so SagaService can read the stable alias
/// and store it as the saga_type column — survives class or namespace renames.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SagaTypeNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
