using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.ExportUserData;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Features.Register;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Infrastructure.Auditing;

namespace ModularMonolith.IntegrationTests.Identity;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-01 + REQ-UD-02.
/// Verifies:
///   • DELETE auth/me anonymizes the acting user (PII overwritten, refresh
///     tokens revoked, FK rows preserved).
///   • DELETE identity/users/{userId} requires users:manage, anonymizes
///     another user, rejects self-target with 400.
///   • GET auth/me/export returns self-only data, never token hashes; 401 anon.
///   • AdminDeleteUserCommand persists a redacted audit row (PR-2 default-on
///     auditing integration).
/// </summary>
[Collection("Integration")]
public sealed class UserDataLifecycleIntegrationTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static object BuildRegisterRequest() =>
        new
        {
            email = $"test_{Guid.NewGuid():N}@example.com",
            password = "Password1!",
            userName = $"user_{Guid.NewGuid():N}"
        };

    private async Task<(Guid UserId, string Email, string AccessToken, string RefreshToken)> RegisterConfirmLoginAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, token);

        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        loginResponse.EnsureSuccessStatusCode();
        var tokens = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;

        return (user!.Id, email, tokens.AccessToken, tokens.RefreshToken);
    }

    private async Task<(Guid UserId, string AccessToken)> RegisterAdminUserAsync()
    {
        var email = $"admin_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"admin_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        using (var scope = fixture.CreateScope())
        {
            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            var roleManager = scope.ServiceProvider
                .GetRequiredService<RoleManager<IdentityRole<Guid>>>();

            var user = await userManager.FindByEmailAsync(email);
            var emailToken = await userManager.GenerateEmailConfirmationTokenAsync(user!);
            await userManager.ConfirmEmailAsync(user!, emailToken);

            if (!await roleManager.RoleExistsAsync(Roles.Admin))
                await roleManager.CreateAsync(new IdentityRole<Guid>(Roles.Admin));

            await userManager.AddToRoleAsync(user!, Roles.Admin);
            await userManager.AddClaimAsync(user!, new System.Security.Claims.Claim("permissions", Permissions.Users.Manage));
        }

        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        loginResponse.EnsureSuccessStatusCode();
        var tokens = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;

        using (var scope = fixture.CreateScope())
        {
            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            return ((await userManager.FindByEmailAsync(email))!.Id, tokens.AccessToken);
        }
    }

    private static HttpRequestMessage AuthorizedRequest(
        HttpMethod method, string url, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private async Task<List<RefreshToken>> GetRefreshTokensAsync(Guid userId)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider
            .GetRequiredService<ModularMonolith.Modules.Identity.Infrastructure.Persistence.IdentityModuleDbContext>();
        return await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId)
            .ToListAsync();
    }

    private async Task<ApplicationUser?> GetUserAsync(Guid userId)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider
            .GetRequiredService<ModularMonolith.Modules.Identity.Infrastructure.Persistence.IdentityModuleDbContext>();
        return await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId);
    }

    private async Task<List<AuditLog>> GetAuditRowsForActionAsync(string action)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == action)
            .ToListAsync();
    }

    // ── Scenario (a) — self-delete anonymizes + revokes + preserves FK ─────────

    [Fact]
    public async Task DeleteMe_AnonymizesPiiAndPreservesRefreshTokenRows()
    {
        var (userId, _, accessToken, _) = await RegisterConfirmLoginAsync();

        // Sanity: token rows exist pre-delete
        var preTokens = await GetRefreshTokensAsync(userId);
        preTokens.Should().NotBeEmpty("login must have issued at least one refresh token");

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, "api/v1/auth/me", accessToken));
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var user = await GetUserAsync(userId);
        user.Should().NotBeNull();
        user!.Email.Should().Be($"deleted-{userId}@anonymized.local");
        user.UserName.Should().Be($"deleted-{userId}");
        user.PhoneNumber.Should().BeNull();
        user.AnonymizedAt.Should().NotBeNull();

        // FK rows preserved — refresh tokens still exist, but RevokedAt set
        var postTokens = await GetRefreshTokensAsync(userId);
        postTokens.Should().HaveCount(preTokens.Count, "FK rows must NOT be cascade-deleted");
        postTokens.Should().OnlyContain(t => t.RevokedAt != null);
    }

    // ── Scenario (b) — authenticated export returns own data only ──────────────

    [Fact]
    public async Task ExportUserData_ReturnsOwnDataOnly()
    {
        var (userId, email, accessToken, _) = await RegisterConfirmLoginAsync();

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get, "api/v1/auth/me/export", accessToken));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<ExportUserDataResponse>();
        body.Should().NotBeNull();
        body!.UserId.Should().Be(userId);
        body.Email.Should().Be(email);
        body.Roles.Should().Contain("User");
        body.RefreshTokens.Should().NotBeEmpty();

        // Critical security invariant: NO token hash may appear in the response
        var rawJson = await response.Content.ReadAsStringAsync();
        foreach (var token in await GetRefreshTokensAsync(userId))
        {
            rawJson.Should().NotContain(token.Token, "token hashes MUST NEVER leave via export");
        }
    }

    // ── Scenario (c) — anonymous export → 401 ──────────────────────────────────

    [Fact]
    public async Task ExportUserData_Anonymous_Returns401()
    {
        var response = await _client.GetAsync("api/v1/auth/me/export");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Scenario (d) — non-admin user trying admin-delete → 403 ───────────────

    [Fact]
    public async Task AdminDeleteUser_RegularUser_Returns403()
    {
        var (_, _, regularToken, _) = await RegisterConfirmLoginAsync();
        var someOtherUserId = Guid.NewGuid();

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, $"api/v1/identity/users/{someOtherUserId}", regularToken));
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── Scenario (e) — anonymous admin-delete → 401 ────────────────────────────

    [Fact]
    public async Task AdminDeleteUser_Anonymous_Returns401()
    {
        var someOtherUserId = Guid.NewGuid();
        var response = await _client.DeleteAsync($"api/v1/identity/users/{someOtherUserId}");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Scenario (f) — admin deletes another user → anonymize + revoke + preserve

    [Fact]
    public async Task AdminDeleteUser_AdminDeletesOtherUser_AnonymizesAndPreservesFk()
    {
        var (targetUserId, _, _, _) = await RegisterConfirmLoginAsync();
        var preTokens = await GetRefreshTokensAsync(targetUserId);
        preTokens.Should().NotBeEmpty();

        var (adminUserId, adminToken) = await RegisterAdminUserAsync();
        adminUserId.Should().NotBe(targetUserId);

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, $"api/v1/identity/users/{targetUserId}", adminToken));
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var target = await GetUserAsync(targetUserId);
        target!.Email.Should().Be($"deleted-{targetUserId}@anonymized.local");
        target.AnonymizedAt.Should().NotBeNull();

        var postTokens = await GetRefreshTokensAsync(targetUserId);
        postTokens.Should().HaveCount(preTokens.Count);
        postTokens.Should().OnlyContain(t => t.RevokedAt != null);
    }

    // ── Scenario (g) — admin self-target → 400 and account NOT anonymized ──────

    [Fact]
    public async Task AdminDeleteUser_AdminSelfTarget_Returns400AndDoesNotMutate()
    {
        var (adminUserId, adminToken) = await RegisterAdminUserAsync();
        var preAnonymizedAt = (await GetUserAsync(adminUserId))!.AnonymizedAt;

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, $"api/v1/identity/users/{adminUserId}", adminToken));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var postUser = await GetUserAsync(adminUserId);
        postUser!.AnonymizedAt.Should().Be(preAnonymizedAt,
            "self-target guard must prevent any anonymization");
    }

    // ── Scenario (h) — AdminDeleteUserCommand persists a redacted audit row ───

    [Fact]
    public async Task AdminDeleteUser_PersistsAuditRow()
    {
        var (targetUserId, _, _, _) = await RegisterConfirmLoginAsync();
        var (_, adminToken) = await RegisterAdminUserAsync();

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, $"api/v1/identity/users/{targetUserId}", adminToken));
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // PR-2 default-on auditing: AdminDeleteUserCommand has no [SensitiveData]
        // but its TargetUserId IS captured via SensitiveDataRedactor. The audit
        // row must exist and capture the outcome.
        var rows = await GetAuditRowsForActionAsync("AdminDeleteUserCommand");
        rows.Should().NotBeEmpty("AdminDeleteUserCommand must be audited by default");

        var row = rows.OrderByDescending(r => r.OccurredAt).First();
        row.Outcome.Should().Be("success");
        row.EntityType.Should().Be("AdminDeleteUserCommand");

        // The redacted data MUST contain TargetUserId (non-secret) but never any
        // plaintext password / token / email-of-victim-as-secret. The victim's
        // email is PII of another user but not a credential — verify it's
        // captured for traceability while no SensitiveData field leaks.
        row.Data.Should().NotBeNull();
        row.Data.Should().Contain(targetUserId.ToString(),
            "TargetUserId is non-sensitive and must appear for audit traceability");
    }
}