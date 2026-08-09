using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Closes the remaining forwarded-headers gap: that the rate limiter
/// partitions on the post-forwarding client IP, not on the proxy's
/// transport-level address.
///
/// Without this assertion, two clients behind the same trusted proxy
/// would share a single rate-limit bucket — one noisy client could
/// exhaust the budget for everyone else routed through that proxy.
///
/// The fixture configures <c>PermitLimit = 3</c> (low enough to exhaust
/// quickly) and trusts 127.0.0.1 so the X-Forwarded-For header is honoured.
/// </summary>
[Collection("MiddlewareBehaviour.RateLimited")]
public sealed class RateLimiterPartitioningTests(RateLimitedFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string xff)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        if (xff.Length > 0)
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", xff);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task SameForwardedClientIp_SharesOneRateLimitBucket()
    {
        // Three requests under the limit succeed; the fourth is rejected.
        // All four carry the same X-Forwarded-For, so they share a bucket.
        for (var i = 0; i < 3; i++)
        {
            var ok = await SendAsync(_client, "203.0.113.10");
            ok.StatusCode.Should().Be(HttpStatusCode.OK, $"request {i + 1}/3 must succeed");
        }

        var rejected = await SendAsync(_client, "203.0.113.10");
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "after 3 permits, the 4th request from the same forwarded IP must be throttled");
    }

    [Fact]
    public async Task DifferentForwardedClientIps_HaveSeparateRateLimitBuckets()
    {
        // Exhaust one client's bucket, then prove a different forwarded IP
        // still has its full budget. This is the test that proves the rate
        // limiter keys on RemoteIpAddress AFTER forwarding — without it, a
        // single noisy proxy tenant could DoS the whole API.
        for (var i = 0; i < 3; i++)
        {
            var warmup = await SendAsync(_client, "203.0.113.20");
            warmup.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var firstIpOver = await SendAsync(_client, "203.0.113.20");
        firstIpOver.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        var differentIp = await SendAsync(_client, "198.51.100.30");
        differentIp.StatusCode.Should().Be(HttpStatusCode.OK,
            "a different forwarded client IP must have its own bucket; " +
            "if this returns 429 the rate limiter is keying on the " +
            "transport-level source instead of the forwarded IP");
    }
}
