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

        // REUSE DETECTION: presenting a revoked/expired token is a theft signal —
        // revoke every active token of the user so a stolen chain dies entirely
        if (!existingToken.IsActive(utcNow))
        {
            var activeTokens = await dbContext.RefreshTokens
                .Where(t => t.UserId == existingToken.UserId && t.RevokedAt == null)
                .ToListAsync(ct);

            foreach (var token in activeTokens)
                token.Revoke(utcNow);

            await dbContext.SaveChangesAsync(ct);
            return IdentityErrors.InvalidRefreshToken;
        }

        var user = await userManager.FindByIdAsync(existingToken.UserId.ToString());
        if (user is null)
            return IdentityErrors.InvalidRefreshToken;

        // ROTATION: revoke old, issue new — atomic in one SaveChangesAsync
        existingToken.Revoke(utcNow);

        var (newRefreshToken, newRawToken) = Domain.RefreshToken.Create(user.Id, jwtSettings.Value.RefreshTokenDays, utcNow);
        dbContext.RefreshTokens.Add(newRefreshToken);

        await dbContext.SaveChangesAsync(ct);

        var roles = await userManager.GetRolesAsync(user);
        var permissions = await permissionService.GetPermissionsAsync(user);
        var accessToken = jwtService.GenerateAccessToken(user.Id, user.Email!, permissions, roles);

        return new RefreshTokenResponse(
            accessToken,
            newRawToken,
            newRefreshToken.ExpiresAt);
    }
}
