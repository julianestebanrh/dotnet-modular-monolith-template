using System.Reflection;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Shared.Application.Pipeline;

/// <summary>
/// Reflection-based redactor that walks public instance properties of a command and
/// replaces values marked with <see cref="SensitiveDataAttribute"/> with the literal
/// placeholder <c>***REDACTED***</c>. Used by the audit decorator to ensure secrets
/// (passwords, tokens) never reach <c>shared.audit_logs</c> in plaintext.
/// </summary>
public static class SensitiveDataRedactor
{
    public const string RedactedPlaceholder = "***REDACTED***";

    /// <summary>
    /// Returns a dictionary of property name → value. Properties marked with
    /// <see cref="SensitiveDataAttribute"/> are replaced with <see cref="RedactedPlaceholder"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Redact<T>(T command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var result = new Dictionary<string, object?>();
        var properties = command.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (var property in properties)
        {
            // Skip indexers (e.g., record 'EqualityContract' is a property, but on a sealed record
            // the compiler generates a hidden EqualityContract. We only want the user-defined
            // public properties — that means non-indexer properties too. Indexers are excluded by
            // their name typically being 'Item'; we filter to be defensive.
            if (property.GetIndexParameters().Length > 0)
                continue;

            var value = property.GetValue(command);

            if (property.GetCustomAttribute<SensitiveDataAttribute>(inherit: true) is not null)
            {
                result[property.Name] = RedactedPlaceholder;
            }
            else
            {
                result[property.Name] = value;
            }
        }

        return result;
    }
}
