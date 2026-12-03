using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Features.DeleteAccount;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-01: Self-service account anonymization.
/// Resolves the acting user via <c>ICurrentUser.UserId</c>, overwrites PII
/// (preserving FK rows), and revokes all of the user's refresh tokens in the
/// same transaction. Audited by default via the shared pipeline (PR-2).
/// </summary>
internal sealed class DeleteAccountCommandHandler(
    IdentityModuleDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<DeleteAccountCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(DeleteAccountCommand command, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId.ToString());
        if (user is null)
            return IdentityErrors.UserNotFound;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        user.Anonymize(utcNow);

        // Revoke all active refresh tokens for the acting user — same pattern
        // as RefreshTokenCommand's reuse-detection branch. The token ROWS stay
        // (FK preserved) — only RevokedAt is set.
        var activeTokens = await dbContext.RefreshTokens
            .Where(t => t.UserId == currentUser.UserId && t.RevokedAt == null)
            .ToListAsync(ct);

        foreach (var token in activeTokens)
            token.Revoke(utcNow);

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}