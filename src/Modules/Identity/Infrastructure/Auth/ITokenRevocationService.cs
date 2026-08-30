namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Identity-module-owned abstraction for revoking JWT access tokens before their natural expiry.
///
/// The implementation backs the denylist with <see cref="ModularMonolith.Shared.Application.Ports.ICacheService"/>
/// (Redis in production / Testcontainers Redis in tests). Each revoked JTI is written to a
/// namespaced cache key with a TTL equal to the token's remaining lifetime — once the TTL
/// elapses, the natural JWT lifetime validator rejects the token on its own, so the cache
/// entry can be safely garbage-collected.
///
/// This is a deliberate ADDITIONAL check layered on top of <c>JwtBearerOptions.TokenValidationParameters</c>;
/// it does NOT replace the standard issuer/signature/lifetime validation. Tokens with no JTI
/// claim are simply not tracked — they are already gated by every other validator.
/// </summary>
internal interface ITokenRevocationService
{
    /// <summary>
    /// Adds the given JTI to the denylist until the token's natural expiry.
    /// If <paramref name="expiresAtUtc"/> is in the past (or exactly now), the call is a no-op:
    /// the token is already invalid and a cache write would either waste an entry or risk a
    /// non-positive TTL on some <see cref="ModularMonolith.Shared.Application.Ports.ICacheService"/> backends.
    /// </summary>
    Task RevokeAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken ct = default);

    /// <summary>
    /// Returns <c>true</c> if the JTI has been revoked and the denylist entry has not expired.
    /// Returns <c>false</c> for unknown JTIs, JTIs whose denylist entry has expired, or empty/null
    /// input — empty/null fails open because the denylist is an additional check, not a replacement.
    /// </summary>
    Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default);
}
