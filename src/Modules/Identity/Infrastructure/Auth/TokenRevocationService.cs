using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Redis-backed implementation of <see cref="ITokenRevocationService"/>.
///
/// Each call maps to a single Redis operation:
///
/// <list type="bullet">
///   <item>
///     <c>RevokeAsync</c> → <c>ICacheService.SetAsync(revoked-jti:{jti}, true, ttl)</c>
///     where <c>ttl = expiresAt - now</c>. Past-or-now expiries skip the write entirely.
///   </item>
///   <item>
///     <c>IsRevokedAsync</c> → <c>ICacheService.ExistsAsync(revoked-jti:{jti})</c>.
///   </item>
/// </list>
///
/// Lifetime: registered as Singleton in <c>IdentityModule.cs</c>. Justification:
/// <c>ICacheService</c> is Singleton (RedisCacheService wraps a stateless
/// <c>IDistributedCache</c>); <see cref="TimeProvider"/> is Singleton. The service holds no
/// scoped state and is safe to inject into the JWT Bearer auth pipeline (constructed at startup,
/// invoked per request from a singleton-friendly handler delegate).
/// </summary>
internal sealed class TokenRevocationService(
    ICacheService cache,
    TimeProvider timeProvider) : ITokenRevocationService
{
    private const string KeyPrefix = "revoked-jti:";

    public async Task RevokeAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);

        var ttl = expiresAtUtc - timeProvider.GetUtcNow();
        if (ttl <= TimeSpan.Zero)
        {
            // Token is already invalid by lifetime; no point denylisting an already-dead token,
            // and a non-positive TTL could misbehave depending on the ICacheService implementation.
            return;
        }

        await cache.SetAsync($"{KeyPrefix}{jti}", true, ttl, ct);
    }

    public async Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            // Denylist is an additional check, not a replacement for signature/lifetime validation.
            // Empty JTI fails open — the absence of a JTI claim itself is the only signal here.
            return false;
        }

        return await cache.ExistsAsync($"{KeyPrefix}{jti}", ct);
    }
}
