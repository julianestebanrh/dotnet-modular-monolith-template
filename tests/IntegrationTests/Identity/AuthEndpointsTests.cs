using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Features.Register;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class AuthEndpointsTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static object BuildRegisterRequest(string? email = null, string? userName = null) =>
        new
        {
            email = email ?? $"test_{Guid.NewGuid():N}@example.com",
            password = "Password1!",
            userName = userName ?? $"user_{Guid.NewGuid():N}"
        };

    /// <summary>
    /// Registers a user, confirms email via UserManager (direct scope), and returns credentials.
    /// Email confirmation is required by the Identity module before Login succeeds.
    /// </summary>
    private async Task<(string Email, string Password)> RegisterAndConfirmAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        var password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        var registerResponse = await _client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName });
        registerResponse.EnsureSuccessStatusCode();

        // Confirm email directly via UserManager so Login passes the EmailConfirmed check
        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<
                ModularMonolith.Modules.Identity.Domain.ApplicationUser>>();

        var user = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, token);

        return (email, password);
    }

    private async Task<LoginResponse> LoginAsync(string email, string password)
    {
        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Register_WithValidData_Returns201()
    {
        var response = await _client.PostAsJsonAsync("api/v1/auth/register", BuildRegisterRequest());

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var body = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        body.Should().NotBeNull();
        body!.UserId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Login_WithValidCredentials_ReturnsTokens()
    {
        var (email, password) = await RegisterAndConfirmAsync();

        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<LoginResponse>();
        body.Should().NotBeNull();
        body!.AccessToken.Should().NotBeNullOrWhiteSpace();
        body.RefreshToken.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Login_WithInvalidPassword_Returns400WithGenericMessage()
    {
        var (email, _) = await RegisterAndConfirmAsync();

        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password = "WrongPassword1!" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadAsStringAsync();
        // Anti-enumeration: never reveal "not found" or distinguish wrong password from missing user
        body.Should().NotContainEquivalentOf("not found");
        body.Should().NotContainEquivalentOf("does not exist");
    }

    [Fact]
    public async Task Login_WithNonExistentEmail_Returns400WithSameGenericMessage()
    {
        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email = $"nonexistent_{Guid.NewGuid():N}@example.com", password = "Password1!" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadAsStringAsync();
        // Same status code and no enumeration-revealing message
        body.Should().NotContainEquivalentOf("not found");
        body.Should().NotContainEquivalentOf("does not exist");
    }

    [Fact]
    public async Task RefreshToken_WithValidToken_ReturnsNewTokens()
    {
        var (email, password) = await RegisterAndConfirmAsync();
        var tokens = await LoginAsync(email, password);

        var response = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokens.RefreshToken });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var newTokens = await response.Content.ReadFromJsonAsync<LoginResponse>();
        newTokens.Should().NotBeNull();
        newTokens!.AccessToken.Should().NotBeNullOrWhiteSpace();
        newTokens.RefreshToken.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Logout_RevokesRefreshToken_SubsequentRefreshFails()
    {
        var (email, password) = await RegisterAndConfirmAsync();
        var tokens = await LoginAsync(email, password);

        // Logout — revokes the refresh token
        var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { refreshToken = tokens.RefreshToken })
        };
        logoutRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var logoutResponse = await _client.SendAsync(logoutRequest);
        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Attempting to refresh with the revoked token must fail
        var refreshResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokens.RefreshToken });

        refreshResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetCurrentUser_WithValidToken_ReturnsUserInfo()
    {
        var (email, password) = await RegisterAndConfirmAsync();
        var tokens = await LoginAsync(email, password);

        var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/me");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().ContainEquivalentOf(email);
    }

    [Fact]
    public async Task ForgotPassword_WithNonExistentEmail_Returns204()
    {
        // Anti-enumeration: ForgotPassword always returns 204 regardless of whether email exists
        var response = await _client.PostAsJsonAsync("api/v1/auth/forgot-password",
            new { email = $"nonexistent_{Guid.NewGuid():N}@example.com" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task RefreshToken_Reuse_RevokesEntireFamily_SubsequentRefreshFails()
    {
        // Login → get token A
        var (email, password) = await RegisterAndConfirmAsync();
        var tokensA = await LoginAsync(email, password);

        // Use token A to get token B (valid rotation)
        var rotateResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokensA.RefreshToken });
        rotateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokensB = (await rotateResponse.Content.ReadFromJsonAsync<LoginResponse>())!;
        tokensB.RefreshToken.Should().NotBe(tokensA.RefreshToken);

        // Present token A again (reuse) — theft signal: entire family must be revoked
        var reuseResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokensA.RefreshToken });
        reuseResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Token B must also be rejected — it was part of the compromised family
        var tokenBResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokensB.RefreshToken });
        tokenBResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Register_TriggersOutbox_NotificationsEventHandlerReceivesEvent()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";

        fixture.ClearEmails();

        await _client.PostAsJsonAsync("api/v1/auth/register", BuildRegisterRequest(email));

        // Poll until the Outbox processor fires and FakeEmailSender captures the welcome email.
        // Hangfire may not run in test mode; the Outbox job runs via Hangfire recurring job —
        // we trigger it manually via a scoped call to ProcessOutboxMessagesJob.
        await TriggerOutboxAsync();

        await PollHelper.WaitUntilAsync(
            () => Task.FromResult(fixture.SentEmails.Any(e => e.To == email)),
            timeout: TimeSpan.FromSeconds(10),
            interval: TimeSpan.FromMilliseconds(200));

        fixture.SentEmails.Should().Contain(e => e.To == email);
    }

    /// <summary>Manually runs the Outbox processor within a DI scope (bypasses Hangfire scheduler).</summary>
    private async Task TriggerOutboxAsync()
    {
        using var scope = fixture.CreateScope();
        var job = scope.ServiceProvider
            .GetRequiredService<ModularMonolith.Shared.Infrastructure.Outbox.ProcessOutboxMessagesJob>();
        await job.Execute();
    }

    /// <summary>
    /// Extracts the confirmation token from the email body by locating the confirm-email link
    /// and parsing the "token" query parameter. The token is URL-decoded before being returned.
    /// </summary>
    private static string ExtractConfirmationToken(string emailBody)
    {
        foreach (var line in emailBody.Split('\n'))
        {
            if (!line.Contains("/auth/confirm-email", StringComparison.Ordinal))
                continue;

            var url = line.Trim();
            var queryIndex = url.IndexOf('?');
            if (queryIndex < 0)
                continue;

            var queryString = url[queryIndex..];
            var queryParams = QueryHelpers.ParseQuery(queryString);

            if (queryParams.TryGetValue("token", out var tokenValues))
                return Uri.UnescapeDataString(tokenValues.ToString());
        }

        throw new InvalidOperationException(
            "Could not find a confirm-email link containing a 'token' parameter in the email body.");
    }

    [Fact]
    public async Task OutboxFlow_Register_Confirm_Login_FullLoop()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        fixture.ClearEmails();

        // Step 1 — Register
        var registerResponse = await _client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName });
        registerResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // Step 2 — Trigger the Outbox manually (Hangfire doesn't run in test mode)
        await TriggerOutboxAsync();

        // Step 3 — Poll until FakeEmailSender captures the confirmation email
        await PollHelper.WaitUntilAsync(
            () => Task.FromResult(fixture.SentEmails.Any(e => e.To == email)),
            timeout: TimeSpan.FromSeconds(10),
            interval: TimeSpan.FromMilliseconds(200));

        // Step 4 — Extract the confirmation token from the email body
        var sentEmail = fixture.SentEmails.First(e => e.To == email);
        var token = ExtractConfirmationToken(sentEmail.Body);
        token.Should().NotBeNullOrWhiteSpace();

        // Step 5 — Confirm email via the real endpoint
        // Build URL manually to avoid double-encoding the token
        var confirmUrl =
            $"api/v1/auth/confirm-email?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
        var confirmResponse = await _client.GetAsync(confirmUrl);
        confirmResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 6 — Login with the same credentials (email confirmed → login must succeed)
        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginBody = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        loginBody.Should().NotBeNull();
        loginBody!.AccessToken.Should().NotBeNullOrWhiteSpace();
        loginBody.RefreshToken.Should().NotBeNullOrWhiteSpace();
    }
}
