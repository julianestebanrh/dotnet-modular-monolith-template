using FluentAssertions;
using ModularMonolith.Modules.Identity.Features.ExportUserData;

namespace ModularMonolith.UnitTests.Identity;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-02 (security invariant):
/// the self-export DTO MUST NOT contain refresh-token hashes. A leaked DB
/// already has those; exposing them via the user's own export would defeat
/// the SHA-256 storage policy in CLAUDE.md §7. This is the canonical unit
/// test for that invariant.
/// </summary>
public sealed class UserDataExporterTests
{
    private static readonly DateTime FixedUtcNow = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string[] UserOnlyRoles = ["User"];

    [Fact]
    public void Build_ProjectsProfileAndRoles()
    {
        var userId = Guid.NewGuid();

        var response = UserDataExporter.Build(
            userId: userId,
            email: "alice@example.com",
            userName: "alice",
            createdAt: FixedUtcNow,
            anonymizedAt: null,
            roles: UserOnlyRoles,
            tokens: []);

        response.UserId.Should().Be(userId);
        response.Email.Should().Be("alice@example.com");
        response.UserName.Should().Be("alice");
        response.CreatedAt.Should().Be(FixedUtcNow);
        response.AnonymizedAt.Should().BeNull();
        response.Roles.Should().BeEquivalentTo(UserOnlyRoles);
    }

    [Fact]
    public void Build_ProjectsTokenMetadataButNeverHash()
    {
        var userId = Guid.NewGuid();
        var expiresAt = FixedUtcNow.AddDays(7);
        var revokedAt = FixedUtcNow.AddDays(1);

        var token1 = new RefreshTokenMetadata(expiresAt, null);
        var token2 = new RefreshTokenMetadata(expiresAt, revokedAt);

        var response = UserDataExporter.Build(
            userId: userId,
            email: "alice@example.com",
            userName: "alice",
            createdAt: FixedUtcNow,
            anonymizedAt: null,
            roles: UserOnlyRoles,
            tokens: [token1, token2]);

        response.RefreshTokens.Should().HaveCount(2);
        response.RefreshTokens[0].ExpiresAt.Should().Be(expiresAt);
        response.RefreshTokens[0].RevokedAt.Should().BeNull();
        response.RefreshTokens[1].RevokedAt.Should().Be(revokedAt);

        // Critical security invariant: token hashes never appear in the DTO.
        // System.Text.Json serializes records by their init-only properties;
        // neither RefreshTokenMetadata nor ExportUserDataResponse has a Token
        // property. Verified by inspecting the record surface.
        typeof(RefreshTokenMetadata).GetProperties()
            .Select(p => p.Name)
            .Should().NotContain("Token");
        typeof(ExportUserDataResponse).GetProperties()
            .Select(p => p.Name)
            .Should().NotContain("Token");
    }

    [Fact]
    public void Build_AnonymizedAccountIsReflectedInExport()
    {
        var userId = Guid.NewGuid();
        var anonymizedAt = FixedUtcNow.AddDays(30);

        var response = UserDataExporter.Build(
            userId: userId,
            email: $"deleted-{userId}@anonymized.local",
            userName: $"deleted-{userId}",
            createdAt: FixedUtcNow,
            anonymizedAt: anonymizedAt,
            roles: UserOnlyRoles,
            tokens: []);

        response.AnonymizedAt.Should().Be(anonymizedAt);
    }
}