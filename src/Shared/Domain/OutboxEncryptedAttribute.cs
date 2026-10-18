namespace ModularMonolith.Shared.Domain;

/// <summary>
/// Marks a top-level string event property for Data Protection encryption when persisted to the
/// Outbox, decryption before dispatch, and redaction after processing. On positional records,
/// apply as <c>[property: OutboxEncrypted]</c> so the generated property carries the marker.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class OutboxEncryptedAttribute : Attribute;
