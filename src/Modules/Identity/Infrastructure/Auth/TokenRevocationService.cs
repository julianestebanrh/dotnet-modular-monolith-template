using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>Scoped PostgreSQL denylist. Writes are staged in the caller's Identity unit of work.</summary>
internal sealed class TokenRevocationService(
    IdentityModuleDbContext dbContext,
    TimeProvider timeProvider) : ITokenRevocationService
{
    public async Task RevokeAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        var now = timeProvider.GetUtcNow();
        if (expiresAtUtc <= now) return;

        if (dbContext.RevokedAccessTokens.Local.Any(t => t.Jti == jti)
            || await IsRevokedAsync(jti, ct)) return;

        dbContext.RevokedAccessTokens.Add(RevokedAccessToken.Create(jti, expiresAtUtc.UtcDateTime, now.UtcDateTime));
    }

    public Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(jti)
            ? Task.FromResult(false)
            : dbContext.RevokedAccessTokens.AsNoTracking().AnyAsync(t => t.Jti == jti, ct);
}
