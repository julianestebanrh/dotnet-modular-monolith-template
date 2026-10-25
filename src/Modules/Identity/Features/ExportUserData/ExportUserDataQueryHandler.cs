using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Features.ExportUserData;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-02: Self-export handler. Filters by
/// <c>ICurrentUser.UserId</c> so another user's data can never leak through
/// this endpoint. Returns profile + roles + refresh-token metadata (expiry/
/// revokedAt only — NEVER the token hash).
/// </summary>
internal sealed class ExportUserDataQueryHandler(
    IdentityModuleDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser) : IQueryHandler<ExportUserDataQuery, ExportUserDataResponse>
{
    public async Task<ErrorOr<ExportUserDataResponse>> Handle(ExportUserDataQuery query, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId.ToString());
        if (user is null)
            return IdentityErrors.UserNotFound;

        // Tokens: metadata only (expiry + revokedAt). Projected in SQL, so the
        // hash column is never read into memory.
        var tokens = await dbContext.RefreshTokens
            .AsNoTracking()
            .Where(t => t.UserId == currentUser.UserId)
            .Select(t => new RefreshTokenMetadata(t.ExpiresAt, t.RevokedAt))
            .ToListAsync(ct);

        var roles = (await userManager.GetRolesAsync(user)).ToList();

        return UserDataExporter.Build(
            userId: user.Id,
            email: user.Email ?? string.Empty,
            userName: user.UserName ?? string.Empty,
            createdAt: user.CreatedAt,
            anonymizedAt: user.AnonymizedAt,
            roles: roles,
            tokens: tokens);
    }
}