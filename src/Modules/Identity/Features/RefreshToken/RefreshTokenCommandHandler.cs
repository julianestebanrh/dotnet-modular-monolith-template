using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.RefreshToken;

internal sealed class RefreshTokenCommandHandler(
    IdentityModuleDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    IJwtService jwtService,
    IPermissionService permissionService,
    IOptions<JwtSettings> jwtSettings,
    TimeProvider timeProvider) : ICommandHandler<RefreshTokenCommand, RefreshTokenResponse>
{
    public async Task<ErrorOr<RefreshTokenResponse>> Handle(RefreshTokenCommand command, CancellationToken ct)
    {
        // Tokens are stored hashed — hash the presented value before lookup
        var tokenHash = Domain.RefreshToken.HashToken(command.RefreshToken);
        var existingToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == tokenHash, ct);

        if (existingToken is null)
            return IdentityErrors.InvalidRefreshToken;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // REUSE DETECTION (theft signal): presenting a token that was ALREADY revoked is a
        // genuine theft indicator — someone is replaying a refresh-token value that has
        // already been exchanged for a newer one, which means the rotation chain has been
        // compromised and the attacker is racing the legitimate client. The correct
        // response is to revoke every other active token the user has: the entire stolen
        // family dies in one shot, forcing re-authentication.
        if (existingToken.IsRevoked)
        {
            var activeTokens = await dbContext.RefreshTokens
                .Where(t => t.UserId == existingToken.UserId && t.RevokedAt == null)
                .ToListAsync(ct);

            foreach (var token in activeTokens)
                token.Revoke(utcNow);

            // A concurrent writer already changed one of these rows; the reuse is rejected either way.
            try { await dbContext.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { }

            return IdentityErrors.InvalidRefreshToken;
        }

        // NATURAL EXPIRY (not a theft signal): a token that simply crossed its
        // RefreshTokenDays lifetime without anything being stolen must be rejected on its
        // own and MUST NOT cascade-revoke the user's other active sessions (e.g. another
        // device's still-valid refresh token). The pre-fix code conflated this with the
        // IsRevoked case and revoked the entire family on every expiry — a real availability
        // bug hiding inside a security control.
        if (existingToken.IsExpired(utcNow))
        {
            return IdentityErrors.InvalidRefreshToken;
        }

        var user = await userManager.FindByIdAsync(existingToken.UserId.ToString());
        if (user is null)
            return IdentityErrors.InvalidRefreshToken;

        // ROTATION: revoke old, issue new — atomic in one SaveChangesAsync
        existingToken.Revoke(utcNow);

        var (newRefreshToken, newRawToken) = Domain.RefreshToken.Create(user.Id, jwtSettings.Value.RefreshTokenDays, utcNow);
        dbContext.RefreshTokens.Add(newRefreshToken);

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent request rotated this same token first. Only one rotation may succeed;
            // the loser gets the generic rejection and no successor token exists for it.
            return IdentityErrors.InvalidRefreshToken;
        }

        var roles = await userManager.GetRolesAsync(user);
        var permissions = await permissionService.GetPermissionsAsync(user);
        var accessToken = jwtService.GenerateAccessToken(user.Id, user.Email!, permissions, roles);

        return new RefreshTokenResponse(
            accessToken,
            newRawToken,
            newRefreshToken.ExpiresAt);
    }
}
