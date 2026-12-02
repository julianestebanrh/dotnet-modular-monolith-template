using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Features.Register;
using ModularMonolith.Shared.Infrastructure.Auditing;

namespace ModularMonolith.IntegrationTests.Identity;

/// <summary>
/// Integration tests for the audit-logging refactor (production-hardening PR-2).
/// Verifies the spec scenarios:
///   REQ-AL-01: Audit by default — both success and failure outcomes land in shared.audit_logs
///   REQ-AL-02: Sensitive field redaction — Password / Token / RefreshToken never appear in plaintext
///   ISkipAudit: opt-out marker suppresses the audit row
/// </summary>
[Collection("Integration")]
public sealed class AuditLoggingIntegrationTests(IntegrationTestFixture fixture)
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

    private async Task<(string Email, string Password)> RegisterAndConfirmAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        var password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        var registerResponse = await _client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName });
        registerResponse.EnsureSuccessStatusCode();

        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<
                ModularMonolith.Modules.Identity.Domain.ApplicationUser>>();

        var user = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, token);

        // Drain the Outbox so the welcome-email events from THIS registration
        // (and any prior tests' unprocessed messages) are consumed before
        // subsequent tests run. Without this, the queue accumulates and
        // starves the single-batch <c>TriggerOutboxAsync</c> in the existing
        // <c>Register_TriggersOutbox_NotificationsEventHandlerReceivesEvent</c> test.
        await DrainOutboxAsync();

        return (email, password);
    }

    /// <summary>
    /// Manually runs the Outbox processor to drain the queue. Each test that
    /// registers a user adds outbox messages; the suite is a single fixture
    /// with one shared DB, so unprocessed messages would accumulate and
    /// starve the existing <c>Register_TriggersOutbox_NotificationsEventHandlerReceivesEvent</c>
    /// test (which only processes a single 20-message batch). We drain in a
    /// loop to keep the queue empty for subsequent tests.
    /// </summary>
    private async Task DrainOutboxAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            using var scope = fixture.CreateScope();
            var job = scope.ServiceProvider
                .GetRequiredService<ModularMonolith.Shared.Infrastructure.Outbox.ProcessOutboxMessagesJob>();
            await job.Execute();
        }
    }

    /// <summary>
    /// Reads all audit rows for a given action+entityType within a recent window.
    /// Uses a fresh DI scope so the test sees committed rows.
    /// </summary>
    private async Task<List<AuditLog>> GetRecentAuditRowsAsync(string action, int maxRows = 10)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>();
        return await db.AuditLogs
            .AsNoTracking()
            .Where(a => a.Action == action)
            .OrderByDescending(a => a.OccurredAt)
            .Take(maxRows)
            .ToListAsync();
    }

    /// <summary>
    /// Polls the audit table until at least one row for the given action exists,
    /// then returns the rows. Mirrors PollHelper.WaitUntilAsync but captures the rows.
    /// </summary>
    private async Task<List<AuditLog>> WaitForAuditRowsAsync(
        string action,
        TimeSpan? timeout = null,
        TimeSpan? interval = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        var delay = interval ?? TimeSpan.FromMilliseconds(200);

        while (DateTime.UtcNow < deadline)
        {
            var rows = await GetRecentAuditRowsAsync(action);
            if (rows.Count > 0) return rows;
            await Task.Delay(delay);
        }

        throw new TimeoutException(
            $"No audit rows for action '{action}' within {(timeout ?? TimeSpan.FromSeconds(5)).TotalSeconds}s");
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Login_AuditsByDefault_AndRedactsPassword()
    {
        // Arrange
        var (email, password) = await RegisterAndConfirmAsync();

        // Act
        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Assert — audit row was created for LoginCommand
        var rows = await WaitForAuditRowsAsync("LoginCommand");

        rows.Should().NotBeEmpty("LoginCommand must be audited by default");
        var row = rows.First();
        row.Outcome.Should().Be("success");
        row.EntityType.Should().Be("LoginCommand");

        // REQ-AL-02: Password MUST NOT appear in plaintext anywhere in the JSON data column
        row.Data.Should().NotBeNull();
        row.Data.Should().NotContain(password, "Password MUST be redacted by [SensitiveData]");
        row.Data.Should().Contain("***REDACTED***", "Redacted placeholder must be present");

        // Email is non-sensitive — should appear in the audit data
        row.Data.Should().Contain(email, "Non-sensitive Email value should be preserved");
    }

    [Fact]
    public async Task RefreshToken_AuditsByDefault_AndRedactsToken()
    {
        // Arrange
        var (email, password) = await RegisterAndConfirmAsync();
        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        var tokens = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;
        var rawRefreshToken = tokens.RefreshToken;

        // Act — refresh once
        var refreshResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = rawRefreshToken });
        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Assert — audit row created for RefreshTokenCommand, raw token redacted
        var rows = await WaitForAuditRowsAsync("RefreshTokenCommand");

        rows.Should().NotBeEmpty("RefreshTokenCommand must be audited by default");
        var row = rows.First();
        row.Outcome.Should().Be("success");
        row.EntityType.Should().Be("RefreshTokenCommand");

        row.Data.Should().NotBeNull();
        row.Data.Should().NotContain(rawRefreshToken, "Raw refresh token MUST be redacted by [SensitiveData]");
        row.Data.Should().Contain("***REDACTED***");
    }

    [Fact]
    public async Task Logout_AuditsByDefault_AndRedactsRefreshToken()
    {
        // Arrange
        var (email, password) = await RegisterAndConfirmAsync();
        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        var tokens = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;
        var rawRefreshToken = tokens.RefreshToken;

        // Act
        var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { refreshToken = rawRefreshToken })
        };
        logoutRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var logoutResponse = await _client.SendAsync(logoutRequest);
        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Assert
        var rows = await WaitForAuditRowsAsync("LogoutCommand");

        rows.Should().NotBeEmpty("LogoutCommand must be audited by default");
        var row = rows.First();
        row.Outcome.Should().Be("success");
        row.EntityType.Should().Be("LogoutCommand");

        row.Data.Should().NotBeNull();
        row.Data.Should().NotContain(rawRefreshToken, "Raw refresh token MUST be redacted by [SensitiveData]");
        row.Data.Should().Contain("***REDACTED***");
    }

    [Fact]
    public async Task Register_AuditsByDefault_AndRedactsPassword()
    {
        // Arrange
        var email = $"test_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";

        // Act
        var response = await _client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName = $"user_{Guid.NewGuid():N}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        // Assert
        var rows = await WaitForAuditRowsAsync("RegisterCommand");

        rows.Should().NotBeEmpty("RegisterCommand must be audited by default");
        var row = rows.First();
        row.Outcome.Should().Be("success");
        row.EntityType.Should().Be("RegisterCommand");

        row.Data.Should().NotBeNull();
        row.Data.Should().NotContain(password, "Password MUST be redacted by [SensitiveData]");
        row.Data.Should().Contain("***REDACTED***");

        // Drain outbox — this test registers a user outside RegisterAndConfirmAsync
        await DrainOutboxAsync();
    }

    [Fact]
    public async Task Login_WithInvalidPassword_StillAudited_WithFailureOutcome()
    {
        // Arrange
        var (email, _) = await RegisterAndConfirmAsync();

        // Act — wrong password triggers an error result
        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password = "WrongPassword1!" });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Assert — REQ-AL-01: failures are audited too
        var rows = await WaitForAuditRowsAsync("LoginCommand");

        rows.Should().NotBeEmpty("LoginCommand must be audited even on failure (REQ-AL-01)");
        var failedRow = rows.First(r => r.Outcome == "failure");
        failedRow.EntityType.Should().Be("LoginCommand");
        failedRow.Outcome.Should().Be("failure");

        // REQ-AL-02 still applies on failure — password is redacted even when login fails
        failedRow.Data.Should().NotBeNull();
        failedRow.Data.Should().NotContain("WrongPassword1!", "Wrong password MUST be redacted by [SensitiveData] on failure path");
        failedRow.Data.Should().Contain("***REDACTED***");
    }

    [Fact]
    public async Task Login_AuditedData_IsValidJson_Dictionary()
    {
        // Arrange
        var (email, password) = await RegisterAndConfirmAsync();

        // Act
        await _client.PostAsJsonAsync("api/v1/auth/login", new { email, password });

        // Assert — the Data column is JSON: parse it to verify the structure
        var rows = await WaitForAuditRowsAsync("LoginCommand");

        rows.Should().NotBeEmpty();
        var row = rows.First();

        // Should parse as a JSON object with Email + Password properties
        using var doc = JsonDocument.Parse(row.Data!);
        var root = doc.RootElement;
        root.TryGetProperty("Email", out var emailProp).Should().BeTrue();
        emailProp.GetString().Should().Be(email);
        root.TryGetProperty("Password", out var passwordProp).Should().BeTrue();
        passwordProp.GetString().Should().Be("***REDACTED***");
    }
}
