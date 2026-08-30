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
        // 1) Refresh-token revocation. Tokens are stored hashed — hash the presented value
        //    before lookup. The DB row is the durable, auditable record of "this session can
        //    no longer be refreshed".
        //
        //    OWNERSHIP CHECK: the presented refresh token must belong to the authenticated
        //    caller. Without this check, any authenticated user who happened to possess
        //    someone else's raw refresh-token value (e.g. a session-hijack scenario) could
        //    revoke that other user's session via /auth/logout — the endpoint only required
        //    the caller to be SOME authenticated identity, not the owner of the presented
        //    token.
        //
        //    On ownership mismatch we silently skip the revocation AND still return
        //    Result.Success — branching the response would create a new oracle that would
        //    let a caller probe whether a given raw token value belongs to someone else
        //    (e.g. by observing whether a follow-up refresh succeeds or fails). The
        //    anti-enumeration rule from the ForgotPassword / ResetPassword fixes applies
        //    here too: the response must look identical whether the token was absent,
        //    already-inactive, or owned by someone else.
        var tokenHash = Domain.RefreshToken.HashToken(command.RefreshToken);
        var refreshToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == tokenHash, ct);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (refreshToken is not null
            && refreshToken.IsActive(utcNow)
            && refreshToken.UserId == command.CallerUserId)
        {
            refreshToken.Revoke(utcNow);
        }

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
        //
        //    Note: the access-token revocation is intentionally UNAFFECTED by the refresh-
        //    token ownership check above. The JTI is the caller's OWN access token (the
        //    bearer pipeline authenticated the principal that owns it), so revoking it is
        //    always the right thing to do regardless of who owns the refresh token in the
        //    request body.
        if (!string.IsNullOrWhiteSpace(command.JwtId) && command.JwtExpiresAt.HasValue)
            await tokenRevocationService.RevokeAsync(command.JwtId, command.JwtExpiresAt.Value, ct);

        return Result.Success;
    }
}
