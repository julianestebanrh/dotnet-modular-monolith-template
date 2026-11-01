namespace ModularMonolith.Modules.Identity.Domain;

/// <summary>A durable revocation of an issued access token, independent of cache availability.</summary>
public sealed class RevokedAccessToken
{
    public string Jti { get; private set; } = string.Empty;
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime RevokedAtUtc { get; private set; }

    private RevokedAccessToken() { }

    public static RevokedAccessToken Create(string jti, DateTime expiresAtUtc, DateTime utcNow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        // JwtService emits a GUID in its 36-character default format.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(jti.Length, 36);
        return new RevokedAccessToken { Jti = jti, ExpiresAtUtc = expiresAtUtc, RevokedAtUtc = utcNow };
    }
}
