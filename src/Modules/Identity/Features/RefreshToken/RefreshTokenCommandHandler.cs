using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.RefreshToken;

internal sealed class RefreshTokenCommandHandler(
    IdentityModuleDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    IJwtService jwtService) : ICommandHandler<RefreshTokenCommand, RefreshTokenResponse>
{
    public async Task<ErrorOr<RefreshTokenResponse>> Handle(RefreshTokenCommand command, CancellationToken ct)
    {
        var existingToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == command.RefreshToken, ct);

        if (existingToken is null || !existingToken.IsActive)
            return IdentityErrors.InvalidRefreshToken;

        var user = await userManager.FindByIdAsync(existingToken.UserId.ToString());
        if (user is null)
            return IdentityErrors.InvalidRefreshToken;

        // ROTATION: revoke old, issue new — atomic in one SaveChangesAsync
        existingToken.Revoke();

        var newRefreshToken = Domain.RefreshToken.Create(user.Id);
        dbContext.RefreshTokens.Add(newRefreshToken);

        await dbContext.SaveChangesAsync(ct);

        var roles = await userManager.GetRolesAsync(user);
        var accessToken = jwtService.GenerateAccessToken(user.Id, user.Email!, roles);

        return new RefreshTokenResponse(
            accessToken,
            newRefreshToken.Token,
            newRefreshToken.ExpiresAt);
    }
}
