using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

internal sealed class LogoutCommandHandler(
    IdentityModuleDbContext dbContext,
    ITokenRevocationService tokenRevocationService,
    TimeProvider timeProvider) : ICommandHandler<LogoutCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(LogoutCommand command, CancellationToken ct)
    {
        // 1) Refresh-token revocation — unchanged. Tokens are stored hashed; hash the presented
        //    value before lookup. The DB row is the durable, auditable record of "this session
        //    can no longer be refreshed".
        var tokenHash = Domain.RefreshToken.HashToken(command.RefreshToken);
        var refreshToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == tokenHash, ct);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (refreshToken is not null && refreshToken.IsActive(utcNow))
            refreshToken.Revoke(utcNow);

        await dbContext.SaveChangesAsync(ct);

        // 2) Access-token revocation — additive. The endpoint extracted the caller's JWT
        //    "jti" + "exp" from the authenticated ClaimsPrincipal. We denylist the JTI in
        //    Redis with a TTL equal to the token's remaining lifetime. The OnTokenValidated
        //    event in IdentityModule.cs consults this denylist on every subsequent request.
        //
        //    If the endpoint didn't supply a JTI (a degenerate case where the JWT was issued
        //    without one, or the principal was assembled differently), we silently skip —
        //    the denylist is an additional check, not a replacement, and the standard
        //    issuer/signature/lifetime validators still gate token validity.
        if (!string.IsNullOrWhiteSpace(command.JwtId) && command.JwtExpiresAt.HasValue)
            await tokenRevocationService.RevokeAsync(command.JwtId, command.JwtExpiresAt.Value, ct);

        return Result.Success;
    }
}
