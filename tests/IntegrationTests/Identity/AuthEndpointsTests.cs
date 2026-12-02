using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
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

    /// <summary>
    /// Registers a user but deliberately skips the email-confirmation step.
    /// Used by tests that need to exercise the <c>!user.EmailConfirmed</c> branch in
    /// <c>LoginCommandHandler</c>.
    /// </summary>
    private async Task<(string Email, string Password)> RegisterWithoutConfirmAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        var password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        var registerResponse = await _client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName });
        registerResponse.EnsureSuccessStatusCode();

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

    /// <summary>
    /// Regression test for the timing-oracle fix in <c>LoginCommandHandler</c>.
    ///
    /// Before the fix: the <c>!user.EmailConfirmed</c> branch returned
    /// <c>IdentityErrors.InvalidCredentials</c> immediately, never invoking
    /// <c>CheckPasswordAsync</c>. An attacker measuring response latency could
    /// distinguish "email exists but unconfirmed" from the wrong-password case purely
    /// from the missing PBKDF2 cost (tens of ms). The response body was already
    /// identical — only the timing leaked.
    ///
    /// After the fix: the branch performs an equivalent real PBKDF2 verification on
    /// the existing user (discarding the result) before returning the same generic
    /// error. This test exercises the branch end-to-end and confirms the response
    /// shape is unchanged (still 400, still the generic <c>Identity.InvalidCredentials</c>
    /// code — not a distinct "email not confirmed" message), proving the fix didn't
    /// introduce a new behavior oracle.
    /// </summary>
    [Fact]
    public async Task Login_WithUnconfirmedEmail_StillReturnsGenericError()
    {
        var (email, password) = await RegisterWithoutConfirmAsync();

        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContainEquivalentOf("not found");
        body.Should().NotContainEquivalentOf("does not exist");
        // The response must surface the generic Identity.InvalidCredentials code —
        // not EmailNotConfirmed or any other branch-distinguishing identifier.
        body.Should().Contain("\"Identity.InvalidCredentials\"");
        body.Should().NotContain("\"Identity.EmailNotConfirmed\"");
    }

    /// <summary>
    /// Regression test for the timing-oracle fix in <c>LoginCommandHandler</c>, lockout branch.
    ///
    /// Before the fix: <c>IsLockedOutAsync(user) == true</c> returned
    /// <c>IdentityErrors.InvalidCredentials</c> immediately, never invoking
    /// <c>CheckPasswordAsync</c> — a third timing-distinguishable branch beyond the
    /// nonexistent-email and wrong-password cases. An attacker could enumerate which
    /// accounts had been locked out (a much smaller set than total registered users)
    /// purely from response latency.
    ///
    /// After the fix: the branch performs a real PBKDF2 verification on the locked-out
    /// user before returning the same generic error. This test forces an account into
    /// the locked-out state (<c>MaxFailedAccessAttempts = 5</c>, per
    /// <c>IdentityModule.cs</c>) and asserts that logging in with the CORRECT password
    /// still returns 400 with the generic <c>Identity.InvalidCredentials</c> code.
    /// </summary>
    [Fact]
    public async Task Login_WithLockedOutAccount_StillReturnsGenericError()
    {
        var (email, password) = await RegisterAndConfirmAsync();

        // Drive the account into the locked-out state via 5 consecutive wrong-password
        // attempts. Each one reaches CheckPasswordAsync → AccessFailedAsync; the 5th hits
        // MaxFailedAccessAttempts and UserManager marks the account as locked out.
        for (var i = 0; i < 5; i++)
        {
            var failedResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
                new { email, password = "WrongPassword1!" });
            failedResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest,
                $"failed attempt #{i + 1} must be rejected before the account locks");
        }

        // The correct password is now useless while the account is locked. The response
        // must use the SAME generic error code as the wrong-password / nonexistent-email /
        // unconfirmed-email branches — no "locked out" / "too many attempts" oracle.
        var response = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContainEquivalentOf("not found");
        body.Should().NotContainEquivalentOf("does not exist");
        body.Should().NotContainEquivalentOf("locked");
        body.Should().NotContainEquivalentOf("too many attempts");
        body.Should().Contain("\"Identity.InvalidCredentials\"");
    }

    // ── Reset password — anti-enumeration ─────────────────────────────────────

    /// <summary>
    /// Generates a real password-reset token for the given email via UserManager (same pattern as
    /// RegisterAndConfirmAsync's use of GenerateEmailConfirmationTokenAsync). The token is what the
    /// /auth/forgot-password email link would carry; the test uses it to exercise the
    /// "valid token, weak password" and "valid token, valid password" branches.
    /// </summary>
    private async Task<string> GeneratePasswordResetTokenAsync(string email)
    {
        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();

        var user = await userManager.FindByEmailAsync(email);
        return await userManager.GeneratePasswordResetTokenAsync(user!);
    }

    [Fact]
    public async Task ResetPassword_WithNonExistentEmail_ReturnsGenericInvalidTokenError()
    {
        // Anti-enumeration: when the email does not exist, the response must NOT reveal "not found"
        // or "does not exist" — must look identical to the "real email, garbage token" case.
        const string garbageToken = "this-token-is-clearly-not-valid-CfDJ8fake";

        var response = await _client.PostAsJsonAsync("api/v1/auth/reset-password", new
        {
            email = $"nonexistent_{Guid.NewGuid():N}@example.com",
            token = garbageToken,
            newPassword = "Password1!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContainEquivalentOf("not found");
        body.Should().NotContainEquivalentOf("does not exist");
        // The generic IdentityErrors.InvalidToken code MUST be the one we see — confirms the fix
        // chose the generic Identity.InvalidToken error (not the raw Identity framework code).
        body.Should().Contain("\"Identity.InvalidToken\"");
        // And the raw framework code "InvalidToken" must NOT leak through as a separate entry —
        // the response is the canonical "Identity.InvalidToken" message only.
        body.Should().NotContain("\"InvalidToken\"");
    }

    [Fact]
    public async Task ResetPassword_WithExistingEmailAndGarbageToken_ReturnsByteIdenticalBodyToNonExistentEmailCase()
    {
        // This is the actual regression-catcher: the two responses must be byte-identical so an
        // attacker probing a list of candidate emails with the same garbage token cannot tell which
        // emails are registered by which error body comes back.
        const string garbageToken = "this-token-is-clearly-not-valid-CfDJ8fake";

        // Case A: real, confirmed user + garbage token
        var (existingEmail, _) = await RegisterAndConfirmAsync();
        var existingResponse = await _client.PostAsJsonAsync("api/v1/auth/reset-password", new
        {
            email = existingEmail,
            token = garbageToken,
            newPassword = "Password1!"
        });

        // Case B: nonexistent email + the same garbage token
        var nonexistentEmail = $"nonexistent_{Guid.NewGuid():N}@example.com";
        var nonexistentResponse = await _client.PostAsJsonAsync("api/v1/auth/reset-password", new
        {
            email = nonexistentEmail,
            token = garbageToken,
            newPassword = "Password1!"
        });

        // Both must be 400 — the "account exists but you sent garbage" case is not a 404
        existingResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        nonexistentResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The byte-identical assertion — the actual anti-enumeration oracle this fix closes
        var existingBody = await existingResponse.Content.ReadAsStringAsync();
        var nonexistentBody = await nonexistentResponse.Content.ReadAsStringAsync();
        existingBody.Should().Be(nonexistentBody);
    }

    [Fact]
    public async Task ResetPassword_WithValidTokenAndWeakPassword_ReturnsSpecificPasswordPolicyError()
    {
        // The fix must NOT over-collapse: when the token itself was valid (the caller already
        // proved possession of the real emailed reset link), specific password-policy errors
        // must still surface so the legitimate user gets useful feedback.
        var (email, _) = await RegisterAndConfirmAsync();
        var validToken = await GeneratePasswordResetTokenAsync(email);

        // Policy: RequireDigit=true, RequireUppercase=true, RequiredLength=8 — "weakpass1"
        // has no uppercase; "WEAKPASS1" has no digit; either is a clean policy-violation example.
        var response = await _client.PostAsJsonAsync("api/v1/auth/reset-password", new
        {
            email,
            token = validToken,
            newPassword = "weakpass1" // valid length, has digit, missing uppercase → PasswordRequiresUpper
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadAsStringAsync();
        // Specific policy violation MUST surface (not the generic Identity.InvalidToken collapse)
        body.Should().NotContainEquivalentOf("Identity.InvalidToken");
        body.Should().ContainEquivalentOf("PasswordRequiresUpper");
    }

    [Fact]
    public async Task ResetPassword_WithValidTokenAndValidPassword_Returns200AndPasswordActuallyChanges()
    {
        // Full happy path: real token + policy-compliant new password → 200, the user can now
        // login with the NEW password, and the OLD password no longer works.
        const string oldPassword = "Password1!";
        var (email, _) = await RegisterAndConfirmAsync();
        var validToken = await GeneratePasswordResetTokenAsync(email);
        const string newPassword = "BrandNewPass1!";

        var resetResponse = await _client.PostAsJsonAsync("api/v1/auth/reset-password", new
        {
            email,
            token = validToken,
            newPassword
        });

        resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // NEW password must now log the user in
        var newLoginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password = newPassword });
        newLoginResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // OLD password must no longer work
        var oldLoginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password = oldPassword });
        oldLoginResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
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

    /// <summary>
    /// Core regression test for the access-token JTI denylist fix.
    ///
    /// Before the fix: Logout only revoked the refresh-token DB row; the JWT access token
    /// itself remained valid for up to <c>JwtSettings:AccessTokenMinutes</c> (default 15).
    /// A stolen/leaked access token continued to authenticate against every authenticated
    /// endpoint until natural expiry — even after the legitimate user logged out.
    ///
    /// After the fix: Logout persists the caller's JTI in PostgreSQL (until the token's
    /// natural expiry), and the JWT bearer pipeline's <c>OnTokenValidated</c> event fails the
    /// request when the presented JTI is in the denylist. The exact same access token,
    /// re-presented immediately after logout, must be rejected with 401.
    /// </summary>
    [Fact]
    public async Task AccessToken_IsRejectedAfterLogout()
    {
        var (email, password) = await RegisterAndConfirmAsync();
        var tokens = await LoginAsync(email, password);

        // Sanity check — the access token is accepted before logout (the denylist is empty
        // for this JTI, so OnTokenValidated passes through).
        var preLogoutRequest = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/me");
        preLogoutRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        var preLogoutResponse = await _client.SendAsync(preLogoutRequest);
        preLogoutResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Logout — bearer token in Authorization header, refresh token in body
        var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { refreshToken = tokens.RefreshToken })
        };
        logoutRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var logoutResponse = await _client.SendAsync(logoutRequest);
        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // The same access token must now be rejected — the JWT lifetime validator still
        // passes (the token is far from expiry), but the OnTokenValidated denylist check
        // fails the request.
        var postLogoutRequest = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/me");
        postLogoutRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var postLogoutResponse = await _client.SendAsync(postLogoutRequest);
        postLogoutResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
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

    /// <summary>
    /// Regression test for the refresh-token ownership check in Logout.
    ///
    /// Before the fix: <c>LogoutCommandHandler</c> looked up the refresh token purely by its
    /// hashed value and revoked it without verifying that the caller authenticated to perform
    /// the logout actually owned that token. Any authenticated user who happened to possess
    /// someone else's raw refresh-token value (e.g. a session-hijack scenario) could revoke
    /// that other user's session via <c>auth/logout</c> — the endpoint only required the
    /// caller to be SOME authenticated identity, not the owner of the presented token.
    ///
    /// After the fix: the endpoint extracts the caller's user id from the validated JWT
    /// (<c>JwtRegisteredClaimNames.Sub</c>, the same claim <c>JwtService</c> stamps the user id
    /// into — see <c>CurrentUserService</c>) and the handler only revokes the refresh-token
    /// row when <c>refreshToken.UserId == command.CallerUserId</c>. If the presented token
    /// belongs to a different user, the handler silently skips revocation and still returns
    /// 204 — no new oracle is created that would let a caller probe whether a given raw token
    /// value belongs to someone else.
    ///
    /// This test verifies the second half of that contract: after a malicious logout attempt
    /// using user A's refresh token while authenticated as user B, user A's refresh token must
    /// still be usable for refresh.
    /// </summary>
    [Fact]
    public async Task Logout_WithAnotherUsersRefreshToken_DoesNotRevokeIt()
    {
        // Two distinct, confirmed users
        var (emailA, passwordA) = await RegisterAndConfirmAsync();
        var (emailB, passwordB) = await RegisterAndConfirmAsync();

        // Each user logs in independently — user A's raw refresh token is the one that
        // user B will try (and fail) to revoke.
        var tokensA = await LoginAsync(emailA, passwordA);
        var tokensB = await LoginAsync(emailB, passwordB);

        // User B authenticates as themselves and presents user A's raw refresh token in
        // the logout body. The endpoint MUST accept the call (no error leaked), but the
        // handler MUST NOT revoke user A's token row.
        var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { refreshToken = tokensA.RefreshToken })
        };
        logoutRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", tokensB.AccessToken);

        var logoutResponse = await _client.SendAsync(logoutRequest);
        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent,
            "the response must look identical to a legitimate logout — silently rejecting " +
            "the revocation protects against an oracle that would reveal token ownership");

        // The actual proof: user A's ORIGINAL refresh token must still be accepted by
        // auth/refresh. If user B's malicious logout had revoked it, this would 400.
        var refreshResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokensA.RefreshToken });

        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK,
            "user A's refresh token must remain active — user B was not its owner");
    }

    /// <summary>
    /// Regression test for the natural-expiry / revocation split in RefreshToken reuse-detection.
    ///
    /// Before the fix: <c>RefreshTokenCommandHandler</c> checked <c>!existingToken.IsActive(utcNow)</c>,
    /// where <c>IsActive = !IsRevoked &amp;&amp; !IsExpired</c>. That single condition fired the
    /// family-wide revocation branch on EITHER a revoked token (true theft signal) OR a merely
    /// expired token (not a theft signal at all — e.g. one of a user's devices naturally crossed
    /// its <c>RefreshTokenDays</c> expiry without anything being stolen). The result was a real
    /// availability bug: a single device's natural token expiry nuked every OTHER active
    /// session that the same user had on every OTHER device.
    ///
    /// After the fix: the handler splits the two conditions. Only <c>existingToken.IsRevoked</c>
    /// triggers the family-wide revocation. A merely-expired token is rejected on its own with
    /// <c>IdentityErrors.InvalidRefreshToken</c> and DOES NOT touch any other token belonging
    /// to the same user.
    ///
    /// This test forces one of two independently-issued refresh tokens into the past directly
    /// in the database (the natural-expiry scenario, faster than waiting days for the real
    /// <c>RefreshTokenDays</c> elapse) and asserts that the other token survives untouched.
    /// </summary>
    [Fact]
    public async Task RefreshToken_NaturalExpiry_DoesNotRevokeOtherActiveSessions()
    {
        // Same user, two independent logins → two independent refresh tokens (tokenA, tokenB).
        // They share a UserId but are distinct rows in identity.refresh_tokens.
        var (email, password) = await RegisterAndConfirmAsync();
        var tokensA = await LoginAsync(email, password);
        var tokensB = await LoginAsync(email, password);

        tokensA.RefreshToken.Should().NotBe(tokensB.RefreshToken,
            "two separate logins must produce distinct refresh tokens — otherwise the test " +
            "is meaningless");

        // Force tokenA's expiry into the past directly in the database. We use
        // ExecuteUpdateAsync so we don't need to load+mutate+save through the entity's
        // private setter — this is a pure test-side mutation to simulate natural expiry.
        var pastUtc = DateTime.UtcNow.AddDays(-1);
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<ModularMonolith.Modules.Identity.Infrastructure.Persistence.IdentityModuleDbContext>();

            // Look up tokenA's row by the stored SHA-256 hash, then push its ExpiresAt
            // into the past. This simulates natural expiry without revoking it — the row's
            // RevokedAt stays null, so the handler's IsRevoked check MUST stay false.
            var tokenHashA = RefreshToken.HashToken(tokensA.RefreshToken);
            var rowsUpdated = await db.RefreshTokens
                .Where(t => t.Token == tokenHashA)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(t => t.ExpiresAt, pastUtc),
                    CancellationToken.None);

            rowsUpdated.Should().Be(1, "exactly one row should have been pushed into the past");
        }

        // tokenA is now naturally-expired but NOT revoked. Presenting it to /auth/refresh
        // must be rejected with 400 InvalidRefreshToken…
        var expiredRefreshResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokensA.RefreshToken });
        expiredRefreshResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a naturally-expired refresh token must be rejected");

        // …and the rejection MUST be scoped to tokenA only. tokenB is still a valid,
        // active session for the same user — if the family-wide nuke had fired (the old
        // bug), this would also return 400.
        var tokenBResponse = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = tokensB.RefreshToken });
        tokenBResponse.StatusCode.Should().Be(HttpStatusCode.OK,
            "tokenB must still be active — natural expiry of tokenA is NOT a theft signal " +
            "and must not cascade-revoke other sessions for the same user");
    }

    [Fact]
    public async Task Register_TriggersOutbox_NotificationsEventHandlerReceivesEvent()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";

        fixture.ClearEmails();

        await _client.PostAsJsonAsync("api/v1/auth/register", BuildRegisterRequest(email));

        // Drain through the public job until FakeEmailSender captures the welcome email. One pass is not enough:
        // a pass claims at most 20 messages, and earlier tests may have left a larger backlog ahead of this one.
        // The recurring Hangfire job is not relied on here.
        await PollHelper.WaitUntilAsync(async () =>
        {
            await TriggerOutboxAsync();
            return fixture.SentEmails.Any(e => e.To == email);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(200));

        var sentEmail = fixture.SentEmails.First(e => e.To == email);
        AssertHtmlLinkMatchesText(sentEmail);
    }

    private static void AssertHtmlLinkMatchesText(SentEmail email)
    {
        email.HtmlBody.Should().NotBeNullOrWhiteSpace();
        var link = email.TextBody.Split('\n').Single(line => line.StartsWith("http", StringComparison.Ordinal) && line.Contains("/auth/", StringComparison.Ordinal));
        Regex.Matches(email.HtmlBody, "href=\"([^\"]+)\"")
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value)).Should().Contain(link);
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

        // Both explicitly enqueued Contract events must be encrypted in PostgreSQL before dispatch.
        using var outboxScope = fixture.CreateScope();
        var db = outboxScope.ServiceProvider.GetRequiredService<
            ModularMonolith.Modules.Identity.Infrastructure.Persistence.IdentityModuleDbContext>();
        var storedMessages = await db.OutboxMessages
            .FromSqlInterpolated($"SELECT * FROM identity.outbox_messages WHERE content ->> 'Email' = {email}")
            .AsNoTracking().ToListAsync();
        storedMessages.Should().HaveCount(2);
        foreach (var message in storedMessages)
        {
            using var document = JsonDocument.Parse(message.Content);
            var field = message.Type == "identity.user-registered" ? "Token" : "ConfirmationToken";
            document.RootElement.GetProperty(field).GetString().Should().StartWith("enc:v1:");
            message.ProcessedOnUtc.Should().BeNull();
        }

        // Step 2 — Drain through the public job, including any earlier tests' pending batches.
        await PollHelper.WaitUntilAsync(async () =>
        {
            await TriggerOutboxAsync();
            return await db.OutboxMessages.AsNoTracking()
                .Where(message => storedMessages.Select(stored => stored.Id).Contains(message.Id))
                .AllAsync(message => message.ProcessedOnUtc != null);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));

        // Step 3 — Poll until FakeEmailSender captures the confirmation email
        await PollHelper.WaitUntilAsync(
            () => Task.FromResult(fixture.SentEmails.Any(e => e.To == email)),
            timeout: TimeSpan.FromSeconds(10),
            interval: TimeSpan.FromMilliseconds(200));

        // Step 4 — Extract the confirmation token from the email body
        var sentEmail = fixture.SentEmails.First(e => e.To == email);
        AssertHtmlLinkMatchesText(sentEmail);
        var token = ExtractConfirmationToken(sentEmail.TextBody);
        token.Should().NotBeNullOrWhiteSpace();
        storedMessages.Should().OnlyContain(message => !message.Content.Contains(token, StringComparison.Ordinal));
        var processedMessages = await db.OutboxMessages.AsNoTracking()
            .Where(message => storedMessages.Select(stored => stored.Id).Contains(message.Id)).ToListAsync();
        foreach (var message in processedMessages)
        {
            using var document = JsonDocument.Parse(message.Content);
            var field = message.Type == "identity.user-registered" ? "Token" : "ConfirmationToken";
            document.RootElement.GetProperty(field).GetString().Should().Be("[redacted]");
            message.Content.Should().NotContain(token).And.NotContain("enc:v1:");
            message.Error.Should().BeNull();
            message.RetryCount.Should().Be(0);
        }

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

    [Fact]
    public async Task ConfirmEmail_WithExistingEmailAndGarbageToken_ReturnsByteIdenticalBodyToNonExistentEmailCase()
    {
        const string garbageToken = "this-token-is-clearly-not-valid-CfDJ8fake";
        var (existingEmail, _) = await RegisterWithoutConfirmAsync();
        var nonexistentEmail = $"nonexistent_{Guid.NewGuid():N}@example.com";

        var existing = await _client.GetAsync(
            $"api/v1/auth/confirm-email?email={Uri.EscapeDataString(existingEmail)}&token={Uri.EscapeDataString(garbageToken)}");
        var nonexistent = await _client.GetAsync(
            $"api/v1/auth/confirm-email?email={Uri.EscapeDataString(nonexistentEmail)}&token={Uri.EscapeDataString(garbageToken)}");

        existing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        nonexistent.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await existing.Content.ReadAsStringAsync()).Should().Be(await nonexistent.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ResetPassword_WithValidToken_RevokesExistingRefreshTokens()
    {
        var (email, password) = await RegisterAndConfirmAsync();
        var session = await LoginAsync(email, password);
        var resetToken = await GeneratePasswordResetTokenAsync(email);

        var reset = await _client.PostAsJsonAsync("api/v1/auth/reset-password",
            new { email, token = resetToken, newPassword = "NewPassword1!" });
        reset.IsSuccessStatusCode.Should().BeTrue();

        var refresh = await _client.PostAsJsonAsync("api/v1/auth/refresh",
            new { refreshToken = session.RefreshToken });
        refresh.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
