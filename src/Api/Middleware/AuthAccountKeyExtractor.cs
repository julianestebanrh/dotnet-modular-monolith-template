using System.Text.Json;

namespace ModularMonolith.Api.Middleware;

/// <summary>
/// Pure parsing half of the auth-rate-limit-by-account fix.
/// <see cref="TryExtractEmail"/> turns a raw JSON request body into a
/// normalized email (trimmed + lowercased) so the <c>"auth-policy"</c>
/// rate limiter can switch its partition key from <c>RemoteIpAddress</c>
/// to the targeted account. Without this, an attacker distributed across
/// N source IPs gets N × permit-limit attempts/min against a single victim.
///
/// The companion <see cref="AuthAccountRateLimitKeyMiddleware"/> handles
/// reading the body stream once and resetting it for model binding — this
/// type owns only the parsing rules, which is the only part with non-trivial
/// behavior worth verifying in isolation.
/// </summary>
internal static class AuthAccountKeyExtractor
{
    /// <summary>
    /// Attempts to pull a normalized email out of <paramref name="jsonBody"/>.
    /// Returns <c>true</c> with a non-empty, trimmed, lowercased email when
    /// the body parses as a JSON object that carries an <c>email</c> property
    /// (case-insensitive lookup) with a non-empty, non-whitespace string value.
    ///
    /// Returns <c>false</c> for malformed JSON, missing/empty/whitespace/null
    /// values, non-string values, or non-object payloads. Never throws —
    /// callers fall back to IP partitioning when this returns false.
    /// </summary>
    public static bool TryExtractEmail(string jsonBody, out string? email)
    {
        email = null;

        if (string.IsNullOrWhiteSpace(jsonBody))
            return false;

        try
        {
            using var document = JsonDocument.Parse(jsonBody);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                // Property lookup is case-insensitive — clients posting
                // { Email: ... } / { EMAIL: ... } / { email: ... } must all
                // collide on the same partition key.
                if (!string.Equals(property.Name, "email", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (property.Value.ValueKind != JsonValueKind.String)
                    return false;

                var raw = property.Value.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                    return false;

                email = raw.Trim().ToLowerInvariant();
                return true;
            }
        }
        catch (JsonException)
        {
            // Malformed JSON is the expected outcome for adversarial input
            // and partial uploads — fall back to IP partitioning silently.
            return false;
        }

        return false;
    }
}