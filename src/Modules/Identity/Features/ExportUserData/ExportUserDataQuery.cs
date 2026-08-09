using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ExportUserData;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-02: Authenticated user exports their
/// own portable account data. The handler filters by <c>ICurrentUser.UserId</c>
/// so another user's data is never returned. Anonymous requests are rejected
/// by the endpoint's <c>RequireAuthorization()</c> gate.
/// </summary>
public sealed record ExportUserDataQuery() : IQuery<ExportUserDataResponse>;

/// <summary>
/// Machine-readable self-export payload. Refresh-token entries include only
/// expiry/revocation timestamps — NEVER the token hash (which would defeat
/// the purpose of hashed storage, see CLAUDE.md §7).
///
/// KNOWN GAP: the design asks for created/expiry metadata, but <c>RefreshToken</c> does not
/// persist a <c>CreatedAt</c> timestamp, so the export omits it. Closing this needs a column
/// plus a forward migration.
///
/// Do not assume callers can derive it from <c>ExpiresAt - JwtSettings.RefreshTokenDays</c>:
/// that only holds if the configured lifetime never changed between issuing the token and
/// reading the export, and the lifetime is server-side configuration a data-subject cannot see.
/// The field is simply missing.
/// </summary>
public sealed record ExportUserDataResponse(
    Guid UserId,
    string Email,
    string UserName,
    DateTime CreatedAt,
    DateTime? AnonymizedAt,
    IReadOnlyList<string> Roles,
    IReadOnlyList<RefreshTokenMetadata> RefreshTokens);

public sealed record RefreshTokenMetadata(
    DateTime ExpiresAt,
    DateTime? RevokedAt);

/// <summary>
/// Pure assembly helper. Lives in the Application namespace so the unit test
/// can verify the "no token hash ever leaves the export" invariant without
/// touching EF Core. The handler feeds it primitives; it returns the DTO.
/// </summary>
public static class UserDataExporter
{
    public static ExportUserDataResponse Build(
        Guid userId,
        string email,
        string userName,
        DateTime createdAt,
        DateTime? anonymizedAt,
        IReadOnlyList<string> roles,
        IReadOnlyList<ModularMonolith.Modules.Identity.Domain.RefreshToken> tokens)
    {
        var tokenMetadata = tokens
            .Select(t => new RefreshTokenMetadata(
                ExpiresAt: t.ExpiresAt,
                RevokedAt: t.RevokedAt))
            .ToList();

        return new ExportUserDataResponse(
            UserId: userId,
            Email: email,
            UserName: userName,
            CreatedAt: createdAt,
            AnonymizedAt: anonymizedAt,
            Roles: roles,
            RefreshTokens: tokenMetadata);
    }
}