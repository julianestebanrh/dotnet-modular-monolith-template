using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Login;

internal sealed class LoginCommandHandler(
    UserManager<ApplicationUser> userManager,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IJwtService jwtService,
    IPermissionService permissionService,
    IdentityModuleDbContext dbContext,
    IOptions<JwtSettings> jwtSettings,
    TimeProvider timeProvider) : ICommandHandler<LoginCommand, LoginResponse>
{
    /// <summary>
    /// Timing-equalization placeholder for the <c>user is null</c> branch.
    /// <see cref="IPasswordHasher{TUser}.VerifyHashedPassword"/> requires a non-null
    /// <c>TUser</c> argument; the default <c>PasswordHasher&lt;TUser&gt;</c> implementation
    /// ignores this argument entirely (verified against
    /// https://github.com/dotnet/aspnetcore/blob/main/src/Identity/Extensions.Core/src/PasswordHasher.cs
    /// — only <c>hashedPassword</c> and <c>providedPassword</c> are read). The instance is
    /// constructed once at class initialization and shared across every request.
    /// </summary>
    private static readonly ApplicationUser DummyUser =
        ApplicationUser.Create(
            "timing-placeholder@local.invalid",
            "timing-placeholder",
            new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    /// <summary>
    /// PBKDF2 hash of a fixed placeholder password, computed once at class initialization
    /// using <c>new PasswordHasher&lt;ApplicationUser&gt;()</c> with the framework defaults
    /// (Identity V3, PBKDF2-HMAC-SHA512, 100,000 iterations). At request time the per-call
    /// cost paid in the <c>user is null</c> branch is exactly the same V3 PBKDF2 verification
    /// cost paid in the wrong-password branch — closing the timing oracle where the response
    /// could otherwise be distinguished by latency alone.
    /// </summary>
    private static readonly string DummyPasswordHash =
        new PasswordHasher<ApplicationUser>().HashPassword(DummyUser, "Timing-Equalization-Placeholder-1!");

    public async Task<ErrorOr<LoginResponse>> Handle(LoginCommand command, CancellationToken ct)
    {
        // ALWAYS return same message — no enumeration: don't distinguish "email not found" vs "wrong password"
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null)
        {
            // Equalize timing cost: perform an equivalent PBKDF2 verification with a dummy
            // hash so the response latency matches the wrong-password branch below. Without
            // this, an attacker measuring response time could infer "this email does not
            // exist" purely from the missing PBKDF2 cost (tens of ms).
            _ = passwordHasher.VerifyHashedPassword(DummyUser, DummyPasswordHash, command.Password);
            return IdentityErrors.InvalidCredentials;
        }

        // Check email confirmation — still return generic message (anti-enumeration).
        // Equalize timing cost with the wrong-password branch by performing a real PBKDF2
        // verification even though we already know the login is rejected. CheckPasswordAsync
        // does NOT touch lockout counters (the separate AccessFailedAsync below is the only
        // counter increment path), so this branch is observably indistinguishable in both
        // response body and lockout state from the wrong-password path.
        if (!user.EmailConfirmed)
        {
            _ = await userManager.CheckPasswordAsync(user, command.Password);
            return IdentityErrors.InvalidCredentials;
        }

        // Check lockout — same generic message; same timing-equalization rationale.
        if (await userManager.IsLockedOutAsync(user))
        {
            _ = await userManager.CheckPasswordAsync(user, command.Password);
            return IdentityErrors.InvalidCredentials;
        }

        var passwordValid = await userManager.CheckPasswordAsync(user, command.Password);
        if (!passwordValid)
        {
            await userManager.AccessFailedAsync(user);
            return IdentityErrors.InvalidCredentials;
        }

        var roles = await userManager.GetRolesAsync(user);
        var permissions = await permissionService.GetPermissionsAsync(user);
        var accessToken = jwtService.GenerateAccessToken(user.Id, user.Email!, permissions, roles);

        // ResetAccessFailedCountAsync saves on its own, so without a transaction it would commit before the
        // refresh token does. One explicit transaction, run through EF's execution strategy
        // (EnableRetryOnFailure forbids a bare BeginTransaction), keeps the counter reset and the token together.
        var strategy = dbContext.Database.CreateExecutionStrategy();
        var refreshToken = default(Domain.RefreshToken)!;
        var rawRefreshToken = "";
        await strategy.ExecuteAsync(async () =>
        {
            // The strategy may re-run this delegate after a transient failure: start from a clean tracker.
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            var tracked = await userManager.FindByIdAsync(user.Id.ToString());
            await userManager.ResetAccessFailedCountAsync(tracked!);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            (refreshToken, rawRefreshToken) = Domain.RefreshToken.Create(user.Id, jwtSettings.Value.RefreshTokenDays, utcNow);
            dbContext.RefreshTokens.Add(refreshToken);
            await dbContext.SaveChangesAsync(ct);

            await transaction.CommitAsync(ct);
        });

        return new LoginResponse(
            accessToken,
            rawRefreshToken,
            refreshToken.ExpiresAt);
    }
}
