using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using Npgsql;

namespace ModularMonolith.Modules.Identity.Features.Logout;

internal sealed class LogoutCommandHandler(
    IdentityModuleDbContext dbContext,
    ITokenRevocationService tokenRevocationService,
    TimeProvider timeProvider) : ICommandHandler<LogoutCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(LogoutCommand command, CancellationToken ct)
    {
        var tokenHash = Domain.RefreshToken.HashToken(command.RefreshToken);
        var refreshToken = await dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.Token == tokenHash, ct);

        for (var attempt = 0; ; attempt++)
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            // Ownership mismatch, absence and inactivity are deliberately silent to avoid an oracle.
            if (refreshToken is not null && refreshToken.UserId == command.CallerUserId && refreshToken.IsActive(utcNow))
                refreshToken.Revoke(utcNow);

            // Always revoke the caller's OWN JTI, regardless of refresh ownership.
            if (!string.IsNullOrWhiteSpace(command.JwtId) && command.JwtExpiresAt.HasValue)
                await tokenRevocationService.RevokeAsync(command.JwtId, command.JwtExpiresAt.Value, ct);

            try
            {
                // One implicit EF transaction commits both writes. No manual transaction is needed
                // (and none may bypass the context's EnableRetryOnFailure execution strategy).
                await dbContext.SaveChangesAsync(ct);
                return Result.Success;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                // Another logout/refresh changed xmin. Reload only this operation's refresh row,
                // then reevaluate ownership/activity without losing the pending JTI revocation.
                if (refreshToken is not null) await dbContext.Entry(refreshToken).ReloadAsync(ct);
            }
            catch (DbUpdateException ex) when (attempt < 2 && ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "pk_revoked_access_tokens" })
            {
                // The pre-check raced another logout. The failed SaveChanges transaction rolled
                // back BOTH writes; detach only our duplicate and retry the refresh write too.
                foreach (var entry in dbContext.ChangeTracker.Entries<RevokedAccessToken>()
                    .Where(e => e.State == EntityState.Added && e.Entity.Jti == command.JwtId).ToList())
                    entry.State = EntityState.Detached;
                if (refreshToken is not null) await dbContext.Entry(refreshToken).ReloadAsync(ct);
            }
        }
    }
}
