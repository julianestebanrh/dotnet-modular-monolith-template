using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Login;

internal sealed class LoginCommandHandler(
    UserManager<ApplicationUser> userManager,
    IJwtService jwtService,
    IPermissionService permissionService,
    IdentityModuleDbContext dbContext,
    IOptions<JwtSettings> jwtSettings,
    TimeProvider timeProvider) : ICommandHandler<LoginCommand, LoginResponse>
{
    public async Task<ErrorOr<LoginResponse>> Handle(LoginCommand command, CancellationToken ct)
    {
        // ALWAYS return same message — no enumeration: don't distinguish "email not found" vs "wrong password"
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null)
            return IdentityErrors.InvalidCredentials;

        // Check email confirmation — still return generic message (anti-enumeration)
        if (!user.EmailConfirmed)
            return IdentityErrors.InvalidCredentials;

        // Check lockout — same generic message
        if (await userManager.IsLockedOutAsync(user))
            return IdentityErrors.InvalidCredentials;

        var passwordValid = await userManager.CheckPasswordAsync(user, command.Password);
        if (!passwordValid)
        {
            await userManager.AccessFailedAsync(user);
            return IdentityErrors.InvalidCredentials;
        }

        await userManager.ResetAccessFailedCountAsync(user);

        var roles = await userManager.GetRolesAsync(user);
        var permissions = await permissionService.GetPermissionsAsync(user);
        var accessToken = jwtService.GenerateAccessToken(user.Id, user.Email!, permissions, roles);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var (refreshToken, rawRefreshToken) = Domain.RefreshToken.Create(user.Id, jwtSettings.Value.RefreshTokenDays, utcNow);
        dbContext.RefreshTokens.Add(refreshToken);
        await dbContext.SaveChangesAsync(ct);

        return new LoginResponse(
            accessToken,
            rawRefreshToken,
            refreshToken.ExpiresAt);
    }
}
