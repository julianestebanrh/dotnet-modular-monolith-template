using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Closes the remaining MEDIUM-severity gap in the rate-limiter: authenticated
/// expensive endpoints (GDPR data export, admin bulk reads, admin destructive
/// deletes) share only the generic per-IP 100/min GlobalLimiter. A token
/// compromised by an authorized admin (or simply a curious legitimate caller)
/// could therefore hammer these endpoints without any per-user throttle, hiding
/// the abuse behind the global budget they share with every other request from
/// the same IP.
///
/// The fix adds two named policies — <c>"admin-policy"</c> and
/// <c>"export-policy"</c> — partitioned by the authenticated
/// <c>sub</c> claim (with an IP-shaped fallback for defensive safety). Every
/// request beyond the per-user budget returns 429, regardless of how much
/// generic budget the caller still has on the shared limiter or the
/// auth-policy IP bucket.
///
/// The fixture pins <c>PermitLimit</c> and <c>AuthPermitLimit</c> to 10 000 so
/// only the new policies can fire. Tests use
/// <c>fixture.Factory.Services.CreateScope()</c> +
/// <see cref="IJwtService"/> directly to forge tokens with deterministic
/// <c>sub</c> claims — Login would not be useful here because the test owns
/// the rate-limit bucket, not the user account.
///
/// For the export tests the handler requires the <c>sub</c> claim to resolve
/// to a real user (<see cref="ExportUserDataQueryHandler"/> calls
/// <c>UserManager.FindByIdAsync</c>), so the suite
/// <see cref="RegisterConfirmLoginAsync">registers+confirms+logs in</see> a
/// fresh user per test and uses the resulting access token. Admin tests do not
/// need a real DB row — they only require the JWT to carry
/// <c>users:manage</c> + role <c>Admin</c>.
/// </summary>
[Collection("MiddlewareBehaviour.AdminAndExportRateLimited")]
public sealed class AdminAndExportRateLimitTests(AdminAndExportRateLimitedFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    /// <summary>
    /// Forges a JWT directly from <see cref="IJwtService"/> so tests can pin
    /// the <c>sub</c> claim to a known <see cref="Guid"/>. Mirrors the helper
    /// used in <c>HangfireDashboardAuthTests</c> — Login is not useful because
    /// the test owns the rate-limit bucket, not a stored RefreshToken.
    /// </summary>
    private string ForgeToken(
        Guid userId,
        IEnumerable<string> permissions,
        IEnumerable<string>? roles = null)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var jwtService = scope.ServiceProvider.GetRequiredService<IJwtService>();
        return jwtService.GenerateAccessToken(
            userId,
            $"test_{userId:N}@example.com",
            permissions,
            roles);
    }

    /// <summary>
    /// Registers, confirms, and logs in a fresh user. Yields a real
    /// access token whose <c>sub</c> claim resolves to a row in the DB —
    /// required by <see cref="ExportUserDataQueryHandler"/>. Pattern lifted
    /// from <c>UserDataLifecycleIntegrationTests</c>.
    /// </summary>
    private async Task<(Guid UserId, string AccessToken)> RegisterConfirmLoginAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email)
                ?? throw new InvalidOperationException($"registered user '{email}' not found");
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
            await userManager.ConfirmEmailAsync(user, token);
        }

        var loginResponse = await _client.PostAsJsonAsync(
            "api/v1/auth/login", new { email, password });
        loginResponse.EnsureSuccessStatusCode();
        var tokens = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;

        // Recover the user id from a fresh lookup — the LoginResponse does not
        // carry it, so fetch once via UserManager.
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email)
                ?? throw new InvalidOperationException($"logged-in user '{email}' not found");
            return (user.Id, tokens.AccessToken);
        }
    }

    private static HttpRequestMessage AuthorizedGet(string url, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    // ── Export policy ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ExportUserData_ExceedsExportPolicyLimit_Returns429()
    {
        // Register+login a real user — required because the handler does
        // FindByIdAsync(currentUser.UserId) and would otherwise 404 the
        // pre-exhaustion requests, masking the rate-limit assertion.
        var (userId, token) = await RegisterConfirmLoginAsync();
        userId.Should().NotBe(Guid.Empty);

        // Two successful requests fill the ExportPermitLimit = 2 bucket.
        // The third request from the same sub must be 429 — it CANNOT be the
        // global limiter (10 000 permits) or the auth-policy limiter
        // (10 000 permits); only the export-policy applies.
        for (var i = 0; i < 2; i++)
        {
            using var ok = await _client.SendAsync(AuthorizedGet("api/v1/auth/me/export", token));
            ok.StatusCode.Should().Be(HttpStatusCode.OK,
                $"request {i + 1}/2 must succeed — the export-policy bucket should " +
                $"still have permits available for this user");
        }

        using var rejected = await _client.SendAsync(AuthorizedGet("api/v1/auth/me/export", token));
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "after ExportPermitLimit requests, the next export from the same " +
            "user id must be 429 — only the export-policy can have rejected it");
    }

    // ── Admin policy ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AdminEndpoint_ExceedsAdminPolicyLimit_Returns429()
    {
        // Forge an admin token — admin endpoints only require the JWT to carry
        // the `users:manage` permission and the `Admin` role; no real user
        // row is needed.
        var adminId = Guid.NewGuid();
        var adminToken = ForgeToken(
            adminId,
            permissions: ["users:manage"],
            roles: ["Admin"]);

        // Three requests fill the AdminPermitLimit = 3 bucket; the fourth is 429.
        for (var i = 0; i < 3; i++)
        {
            using var ok = await _client.SendAsync(
                AuthorizedGet("api/v1/admin/users?pageSize=20", adminToken));
            ok.StatusCode.Should().Be(HttpStatusCode.OK,
                $"admin request {i + 1}/3 must pass the admin-policy bucket");
        }

        using var rejected = await _client.SendAsync(
            AuthorizedGet("api/v1/admin/users?pageSize=20", adminToken));
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "after AdminPermitLimit requests, the next call from the same admin id " +
            "must be 429 — only the admin-policy can have rejected it");
    }

    // ── User-partitioning: separate users, separate buckets ────────────────────

    [Fact]
    public async Task DifferentUsers_HaveSeparateExportBuckets()
    {
        // Two real users (different `sub` claims, different DB rows) share
        // the same client IP / same forwarded IP. Each must hold an independent
        // export-policy bucket.
        var (userIdA, tokenA) = await RegisterConfirmLoginAsync();
        var (userIdB, tokenB) = await RegisterConfirmLoginAsync();
        userIdA.Should().NotBe(userIdB, "the two registrations must produce different user rows");

        // Exhaust user A's export bucket.
        for (var i = 0; i < 2; i++)
        {
            using var okA = await _client.SendAsync(AuthorizedGet("api/v1/auth/me/export", tokenA));
            okA.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var aRejected = await _client.SendAsync(AuthorizedGet("api/v1/auth/me/export", tokenA));
        aRejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "user A is throttled after their export-policy bucket is empty");

        // User B, from the same test client / same IP, must STILL have their
        // full bucket. A 429 here would prove the partition key leaks across
        // users (or is keyed only on IP).
        using var bOk = await _client.SendAsync(AuthorizedGet("api/v1/auth/me/export", tokenB));
        bOk.StatusCode.Should().Be(HttpStatusCode.OK,
            "a different `sub` claim must have its own export-policy bucket; " +
            "if this returns 429 the policy is keyed on IP (or shared globally) " +
            "instead of the authenticated user id");
    }

    [Fact]
    public async Task DifferentUsers_HaveSeparateAdminBuckets()
    {
        // Same symmetric guarantee for the admin-policy: two different admins
        // from the same test client / same forwarded IP must have independent
        // budgets. Without user-id partitioning, both admins would share the
        // single IP-keyed bucket and either could exhaust the other's budget.
        var adminIdA = Guid.NewGuid();
        var adminIdB = Guid.NewGuid();
        adminIdA.Should().NotBe(adminIdB);

        var tokenA = ForgeToken(
            adminIdA,
            permissions: ["users:manage"],
            roles: ["Admin"]);
        var tokenB = ForgeToken(
            adminIdB,
            permissions: ["users:manage"],
            roles: ["Admin"]);

        // Exhaust admin A's bucket.
        for (var i = 0; i < 3; i++)
        {
            using var okA = await _client.SendAsync(
                AuthorizedGet("api/v1/admin/users?pageSize=20", tokenA));
            okA.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var aRejected = await _client.SendAsync(
            AuthorizedGet("api/v1/admin/users?pageSize=20", tokenA));
        aRejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "admin A is throttled after their admin-policy bucket is empty");

        // Admin B, same client / same IP, must STILL have their full bucket.
        using var bOk = await _client.SendAsync(
            AuthorizedGet("api/v1/admin/users?pageSize=20", tokenB));
        bOk.StatusCode.Should().Be(HttpStatusCode.OK,
            "a different `sub` claim must have its own admin-policy bucket; " +
            "if this returns 429 the policy is keyed on IP (or shared globally) " +
            "instead of the authenticated user id");
    }
}
