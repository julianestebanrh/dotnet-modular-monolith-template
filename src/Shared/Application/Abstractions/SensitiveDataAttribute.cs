namespace ModularMonolith.Shared.Application.Abstractions;

/// <summary>
/// Marks a property on a command as containing sensitive data (password, token, etc.).
/// When the audit decorator persists the command to <c>shared.audit_logs</c>, properties
/// carrying this attribute are replaced with <c>***REDACTED***</c> before serialization.
/// The attribute is purely a marker — it has no behavior of its own; <c>SensitiveDataRedactor</c>
/// reflects on it at audit time.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class SensitiveDataAttribute : Attribute;
