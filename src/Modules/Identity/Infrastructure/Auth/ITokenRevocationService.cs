namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Identity-owned, scoped PostgreSQL revocation store. An additional check after normal JWT validation;
/// missing/blank JTIs remain gated by issuer, signature, audience and lifetime validation.
/// Database failures propagate, never becoming a successful authentication.
/// </summary>
internal interface ITokenRevocationService
{
    /// <summary>
    /// Stages a revocation in the current Identity DbContext; the caller must SaveChangesAsync.
    /// Existing JTIs are success; past/current expiry is a no-op. Logout handles concurrent insert races
    /// when saving this row together with refresh-token revocation.
    /// </summary>
    Task RevokeAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken ct = default);

    /// <summary>Primary-key existence query without tracking; blank/unknown JTIs return false.</summary>
    Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default);
}
