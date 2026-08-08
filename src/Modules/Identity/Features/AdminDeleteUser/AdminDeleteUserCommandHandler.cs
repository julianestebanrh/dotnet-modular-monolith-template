using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Features.AdminDeleteUser;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-01 (admin path): Anonymize a target user
/// on behalf of an admin. Distinct from DeleteAccountCommand which resolves
/// the acting user via ICurrentUser — here the TARGET is loaded explicitly
/// from the request, and self-targeting is rejected with 400 to force admins
/// onto the self-service path. FK rows preserved (audit/refresh-token rows survive).
/// </summary>
internal sealed class AdminDeleteUserCommandHandler(
    IdentityModuleDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<AdminDeleteUserCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(AdminDeleteUserCommand command, CancellationToken ct)
    {
        // Self-target guard: admins cannot use this endpoint to delete themselves.
        // The self-service path (DELETE auth/me) is the only way to anonymize
        // your own account — it resolves the acting user via ICurrentUser and
        // revokes the caller's own refresh tokens in the same flow.
        if (command.TargetUserId == currentUser.UserId)
            return Error.Validation(
                "admin.cannot.self.delete",
                "Use DELETE auth/me to delete your own account.");

        var target = await userManager.FindByIdAsync(command.TargetUserId.ToString());
        if (target is null)
            return IdentityErrors.UserNotFound;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        target.Anonymize(utcNow);

        // Revoke all active refresh tokens belonging to the TARGET user
        var activeTokens = await dbContext.RefreshTokens
            .Where(t => t.UserId == command.TargetUserId && t.RevokedAt == null)
            .ToListAsync(ct);

        foreach (var token in activeTokens)
            token.Revoke(utcNow);

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}