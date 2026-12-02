namespace ModularMonolith.Shared.Domain;

/// <summary>
/// Declares a stable alias for a domain event type stored in the outbox.
/// Apply this attribute when a type needs to be rename-safe.
///
/// Without this attribute, the outbox stores the AssemblyQualifiedName — which breaks
/// if the class or namespace is renamed while messages are still queued.
///
/// With this attribute, the stored key is your chosen string and survives any rename.
/// Convention: "module.noun-past-tense" → e.g. "identity.user-registered"
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EventTypeNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
