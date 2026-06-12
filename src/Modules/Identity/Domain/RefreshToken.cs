using System.Security.Cryptography;
using System.Text;
using ModularMonolith.Modules.Identity.Domain.ValueObjects;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Identity.Domain;

public sealed class RefreshToken : Entity<RefreshTokenId>
{
    public Guid UserId { get; private set; }

    /// <summary>
    /// SHA-256 hash (Base64) of the raw token. The raw value is returned ONCE at creation
    /// and never persisted — a leaked database cannot be replayed against the API.
    /// </summary>
    public string Token { get; private set; } = string.Empty;

    /// <summary>Set from JwtSettings:RefreshTokenDays at creation.</summary>
    public DateTime ExpiresAt { get; private set; }

    public DateTime? RevokedAt { get; private set; }

    public bool IsRevoked => RevokedAt.HasValue;
    public bool IsExpired(DateTime utcNow) => utcNow >= ExpiresAt;
    public bool IsActive(DateTime utcNow) => !IsRevoked && !IsExpired(utcNow);

    /// <summary>Required by EF Core for materialization.</summary>
    private RefreshToken() { }

    /// <summary>
    /// Creates a token from 64 cryptographically random bytes.
    /// Returns the entity (stores the hash) and the raw token (give to the client, never store).
    /// Lifetime comes from configuration (JwtSettings:RefreshTokenDays) — callers pass it explicitly.
    /// </summary>
    public static (RefreshToken Entity, string RawToken) Create(Guid userId, int expiryDays, DateTime utcNow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expiryDays);

        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

        var entity = new RefreshToken
        {
            Id = RefreshTokenId.New(),
            UserId = userId,
            Token = HashToken(rawToken),
            ExpiresAt = utcNow.AddDays(expiryDays)
        };

        return (entity, rawToken);
    }

    /// <summary>Hashes a raw token for storage or lookup. Deterministic — no salt needed: input is already 64 random bytes.</summary>
    public static string HashToken(string rawToken) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    public void Revoke(DateTime utcNow) => RevokedAt = utcNow;
}
