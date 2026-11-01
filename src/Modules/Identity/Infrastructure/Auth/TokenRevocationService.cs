using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Exceptions;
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
    TimeProvider timeProvider,
    ILogger<TokenRevocationService>? logger = null) : ITokenRevocationService
{
    private const string KeyPrefix = "revoked-jti:";
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(1);
    private static readonly Action<ILogger, string, Exception?> LogUnavailable = LoggerMessage.Define<string>(
        LogLevel.Error, new EventId(1, "TokenRevocationUnavailable"),
        "Token revocation store unavailable. Exception type: {ExceptionType}");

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

        await ExecuteAsync(async () =>
        {
            await cache.SetAsync($"{KeyPrefix}{jti}", true, ttl, ct).WaitAsync(OperationTimeout, ct);
            return true;
        }, ct);
    }

    public async Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            // Denylist is an additional check, not a replacement for signature/lifetime validation.
            // Empty JTI fails open — the absence of a JTI claim itself is the only signal here.
            return false;
        }

        return await ExecuteAsync(
            () => cache.ExistsAsync($"{KeyPrefix}{jti}", ct).WaitAsync(OperationTimeout, ct), ct);
    }

    private async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            // Redis may ignore cancellation once an operation is queued. WaitAsync bounds
            // the caller independently; a late denylist write is still safe and idempotent.
            return await operation();
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception ex)
        {
            // Never attach the original exception: Redis errors may include keys or values.
            if (logger is not null)
                LogUnavailable(logger, ex.GetType().Name, null);
            throw new TokenRevocationUnavailableException();
        }
    }
}
