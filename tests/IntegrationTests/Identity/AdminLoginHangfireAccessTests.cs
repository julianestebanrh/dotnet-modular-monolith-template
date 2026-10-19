using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Shared.Application.Constants;

namespace ModularMonolith.IntegrationTests.Identity;

/// <summary>
/// Verifies end-to-end Hangfire dashboard access using the real login flow.
/// REQ-HF-AUTH-06 (admin login → dashboard), REQ-HF-AUTH-05 (non-admin → rejected)
/// </summary>
[Collection("Integration")]
public sealed class AdminLoginHangfireAccessTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    // ── Helpers ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a user, confirms email, assigns the Admin role, then logs in.
    /// Returns the raw access token from the login response.
    /// </summary>
    private async Task<string> CreateAndLoginAsAdminAsync()
    {
        var email = $"admin_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"admin_{Guid.NewGuid():N}";

        // Register
        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        // Confirm email + add Admin role directly via UserManager
        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider
            .GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        // Ensure roles exist (seeder runs in Development; in test environment we seed manually)
        if (!await roleManager.RoleExistsAsync(Roles.Admin))
            await roleManager.CreateAsync(new IdentityRole<Guid>(Roles.Admin));

        var user = await userManager.FindByEmailAsync(email);
        var confirmToken = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, confirmToken);
        await userManager.AddToRoleAsync(user!, Roles.Admin);

        // Login via the real endpoint
        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login", new { email, password });
        loginResponse.EnsureSuccessStatusCode();
        var tokens = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        return tokens!.AccessToken;
    }

    /// <summary>
    /// Registers and confirms a regular (non-admin) user, then logs in.
    /// Returns the raw access token from the login response.
    /// </summary>
    private async Task<string> CreateAndLoginAsRegularUserAsync()
    {
        var email = $"user_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();

        var user = await userManager.FindByEmailAsync(email);
        var confirmToken = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, confirmToken);

        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login", new { email, password });
        loginResponse.EnsureSuccessStatusCode();
        var tokens = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        return tokens!.AccessToken;
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetHangfire_AfterAdminLogin_Returns200()
    {
        // REQ-HF-AUTH-06: real admin login produces a JWT with ClaimTypes.Role = "Admin"
        // which passes HangfireRoleAuthorizationFilter
        var adminToken = await CreateAndLoginAsAdminAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, "/hangfire");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var response = await _client.SendAsync(request);

        // The body is included so an intermittent 500 leaves evidence of its cause.
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, because: $"body: {(body.Length > 2000 ? body[..2000] : body)}\nserver errors: {fixture.ServerErrors.Describe()}");
    }

    [Fact]
    public async Task GetHangfire_AfterRegularUserLogin_Returns401Or403()
    {
        // REQ-HF-AUTH-05: regular user JWT has no Admin role claim → filter rejects
        var userToken = await CreateAndLoginAsRegularUserAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, "/hangfire");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }
}
