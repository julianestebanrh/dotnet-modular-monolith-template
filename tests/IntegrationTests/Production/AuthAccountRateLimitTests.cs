using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Closes the credential-stuffing bypass in the <c>"auth-policy"</c> rate
/// limiter. Before this fix, the policy partitioned ONLY on
/// <c>HttpContext.Connection.RemoteIpAddress</c>, so an attacker distributed
/// across N source IPs got N × 10/min attempts against a single victim —
/// defeating the intended per-account cap. The partition key now switches to
/// the email in the request body for routes under <c>/api/v1/auth/*</c>,
/// falling back to IP when the body has no email field (e.g. /auth/refresh).
///
/// The fixture pins <c>AuthPermitLimit = 3</c> so the bucket exhausts in three
/// requests, and <c>PermitLimit = 10 000</c> so the global IP-based limiter
/// never fires first — failures here must therefore be caused by the
/// auth-policy partition key, not by the global limiter.
/// </summary>
[Collection("MiddlewareBehaviour.AuthAccountRateLimited")]
public sealed class AuthAccountRateLimitTests(AuthAccountRateLimitedFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    private static async Task<HttpResponseMessage> PostLoginAsync(
        HttpClient client,
        string email,
        string xForwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/login")
        {
            Content = JsonContent.Create(new
            {
                email,
                password = "irrelevant-Password1!" // Rate limiter runs BEFORE credential validation
            }),
        };

        if (xForwardedFor.Length > 0)
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", xForwardedFor);

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostRefreshAsync(
        HttpClient client,
        string xForwardedFor)
    {
        // RefreshTokenCommand has no `email` field — partition must fall back to IP.
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new { refreshToken = "any-value" }),
        };

        if (xForwardedFor.Length > 0)
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", xForwardedFor);

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        return await client.SendAsync(request);
    }

    // ── Credential-stuffing bypass: closed ───────────────────────────────────

    [Fact]
    public async Task SameEmail_DifferentForwardedIps_SharesOneRateLimitBucket()
    {
        // Three logins for the SAME email from three DIFFERENT forwarded IPs
        // must exhaust the per-account bucket — proving the partition key
        // follows the email, not the source IP. Without the fix, each IP
        // would get its own 3-permit bucket and every request would pass.
        const string targetEmail = "victim@example.com";

        for (var i = 0; i < 3; i++)
        {
            var ok = await PostLoginAsync(_client, targetEmail, $"203.0.113.{10 + i}");
            ok.StatusCode.Should().Be(HttpStatusCode.BadRequest,
                $"request {i + 1}/3 for email '{targetEmail}' from a fresh forwarded IP must be " +
                $"accepted by the rate limiter (the credential check fails downstream with 400, " +
                $"not 429); if this returns 429 the limiter is already keyed on the IP alone.");
        }

        var rejected = await PostLoginAsync(_client, targetEmail, "203.0.113.99");
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "after 3 attempts on the same email, the 4th must be 429 even from a brand-new IP — " +
            "the per-account bucket is now exhausted regardless of where the request originates");
    }

    [Fact]
    public async Task DifferentEmails_SameForwardedIp_HaveSeparateRateLimitBuckets()
    {
        // Exhaust email-A's bucket from IP 198.51.100.40, then prove email-B
        // from the SAME IP still has its full budget. This is the symmetric
        // guarantee — partitioning on email must not collapse into a single
        // bucket per IP.
        const string fixedIp = "198.51.100.40";

        for (var i = 0; i < 3; i++)
        {
            var warmup = await PostLoginAsync(_client, "victim-X@example.com", fixedIp);
            warmup.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        var firstEmailOver = await PostLoginAsync(_client, "victim-X@example.com", fixedIp);
        firstEmailOver.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "the victim-X bucket is now exhausted");

        var differentEmail = await PostLoginAsync(_client, "victim-Y@example.com", fixedIp);
        differentEmail.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a different email from the SAME forwarded IP must have its own bucket; " +
            "if this returns 429 the partition key is leaking across emails (e.g. it's " +
            "still keyed on IP)");
    }

    // ── Regression: refresh (no email field) still partitions on IP ─────────

    [Fact]
    public async Task RefreshToken_WithoutEmailField_PartitionsByIp_NotBlocked()
    {
        // RefreshTokenCommand has no `email` property — the extractor cannot
        // produce a partition key, so the middleware MUST fall back to IP.
        // A fresh forwarded IP therefore has its own full bucket.
        const string firstIp = "192.0.2.50";
        const string secondIp = "192.0.2.51";

        // Three refreshes from IP A — these MUST NOT trip the rate limiter.
        // (The credential check downstream will fail with 400, which is what
        // we assert; a 429 would prove the partition key leaks a different
        // email somehow into the refresh path.)
        for (var i = 0; i < 3; i++)
        {
            var response = await PostRefreshAsync(_client, firstIp);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
                $"refresh attempt {i + 1}/3 from {firstIp} must reach the credential check " +
                $"(400), not the rate limiter (429)");
        }

        // A refresh from a DIFFERENT IP also gets a fresh bucket.
        var differentIp = await PostRefreshAsync(_client, secondIp);
        differentIp.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a refresh from a different forwarded IP must not be throttled — IP fallback " +
            "is the documented behaviour for requests without an email field");
    }
}