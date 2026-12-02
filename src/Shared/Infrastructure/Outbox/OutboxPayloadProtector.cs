using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>Protects only explicitly marked top-level event fields, preserving the JSON envelope.</summary>
public sealed class OutboxPayloadProtector(IDataProtectionProvider provider)
{
    private const string Prefix = "enc:v1:";
    private readonly ConcurrentDictionary<Type, string[]> _encryptedProperties = new();
    private readonly IDataProtector _protector = provider.CreateProtector("ModularMonolith.Outbox.EventFields.v1");

    public string Protect(string typeName, string json) => Rewrite(typeName, json,
        value => value.StartsWith(Prefix, StringComparison.Ordinal) ? value : Prefix + _protector.Protect(value));

    public string Unprotect(string typeName, string json) => Rewrite(typeName, json, UnprotectValue);

    public string Redact(string typeName, string json) => Rewrite(typeName, json, _ => "[redacted]");

    /// <summary>True when the event type carries <see cref="OutboxEncryptedAttribute"/> fields, which are redacted once
    /// the message is processed or dead-lettered.</summary>
    public bool HasEncryptedFields(string typeName) =>
        OutboxEventTypeResolver.Resolve(typeName) is { } type && EncryptedFields(type).Length > 0;

    private string UnprotectValue(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
            return value; // Compatibility with messages queued before field encryption was enabled.
        try
        {
            return _protector.Unprotect(value[Prefix.Length..]);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            // Do not retain the original exception: provider diagnostics may contain credential data.
            throw new CryptographicException("Unable to unprotect outbox event fields.");
        }
    }

    private string Rewrite(string typeName, string json, Func<string, string> transform)
    {
        var type = OutboxEventTypeResolver.Resolve(typeName);
        if (type is null)
            return json;
        var fields = EncryptedFields(type);
        if (fields.Length == 0 || JsonNode.Parse(json) is not JsonObject document)
            return json;

        var changed = false;
        foreach (var field in fields)
        {
            if (document[field] is not JsonValue node || !node.TryGetValue<string>(out var value))
                continue;
            var replacement = transform(value);
            if (replacement == value)
                continue;
            document[field] = replacement;
            changed = true;
        }
        return changed ? document.ToJsonString() : json;
    }

    private string[] EncryptedFields(Type type) => _encryptedProperties.GetOrAdd(type, static eventType => eventType
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(property => property.IsDefined(typeof(OutboxEncryptedAttribute)))
        .Select(property => property.Name).ToArray());
}
