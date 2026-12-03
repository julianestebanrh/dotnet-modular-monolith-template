namespace ModularMonolith.Shared.Infrastructure.Inbox;

/// <summary>
/// Declares a stable deduplication key for an inbox event handler.
/// Apply this attribute when a handler class needs to be rename-safe.
///
/// Without this attribute, the inbox uses handler.GetType().FullName — which means
/// renaming the class or moving it to another namespace invalidates existing inbox records,
/// causing a one-time re-dispatch of already-processed messages.
///
/// With this attribute, the key survives any rename.
/// Convention: "module.noun-past-tense.handler" → e.g. "notifications.user-registered.email-handler"
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class InboxHandlerKeyAttribute(string key) : Attribute
{
    public string Key { get; } = key;
}
