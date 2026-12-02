using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Smoke tests for the forwarded-headers middleware wired as the FIRST pipeline step.
///
/// SCOPE WARNING — what is NOT covered here, and why:
/// every test in this class asserts only that the request returns 200. That proves the
/// pipeline does not crash when X-Forwarded-For is present, but it does not observe
/// <c>Connection.RemoteIpAddress</c>, so it cannot prove any of:
///
///   - RemoteIpAddress is left untouched for an untrusted source (REQ-FH-01)
///   - RemoteIpAddress IS rewritten for a request from a configured trusted proxy
///   - ForwardLimit = 1 actually stops at one hop (REQ-FH-02)
///   - the rate limiter partitions on the forwarded client IP
///
/// All four are now covered by dedicated tests in
/// <see cref="ForwardedHeadersBehaviourTests"/> (trusted-proxy behaviour) and
/// <see cref="RateLimiterPartitioningTests"/> (rate-limiter partitioning), both of which
/// use a test-only <c>IStartupFilter</c> that echoes the post-pipeline
/// <c>RemoteIpAddress</c> back as a response header. The reason those live in their own
/// collections is that the shared <see cref="IntegrationTestFixture"/> does not configure
/// a trusted proxy and does not constrain the rate-limit budget.
///
/// The three 200-only tests below stay in this file because they document the only
/// behaviour observable from a Development-environment factory without a trusted-proxy
/// configuration: a forged X-Forwarded-For does not break the request. They are kept as
/// sanity guards against future regressions in the pipeline itself.
///
/// Important interaction with the fail-closed contract:
/// <see cref="IntegrationTestFixture"/> does NOT configure a trusted proxy, so
/// the forwarded-headers middleware is now UNREGISTERED in this collection (Layer 2
/// of the fail-closed fix — empty allowlist means "trust every source" in
/// ASP.NET Core, so the middleware MUST NOT be added at all). A forged
/// <c>X-Forwarded-For</c> therefore leaves <c>Connection.RemoteIpAddress</c>
/// at the test probe's null-source-IP value (because WebApplicationFactory's
/// in-process transport delivers requests with a null source IP and the probe
/// never stamps one here). The dedicated "middleware is unregistered" coverage
/// lives in <see cref="UnconfiguredForwardedHeadersTests"/>.
/// </summary>
[Collection("Integration")]
public sealed class ForwardedHeadersMiddlewareTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task PlainGet_HealthLive_Returns200()
    {
        // Sanity check — the pipeline is healthy and forwarded headers do not break
        // requests that come directly from the in-process test client.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UntrustedSource_WithXForwardedFor_StillReturns200()
    {
        // Asserts only that a forged X-Forwarded-For does not break the request.
        // It does NOT observe RemoteIpAddress, so it cannot show the header was ignored.
        // The "actually ignored" assertion lives in ForwardedHeadersBehaviourTests.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.42");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task MultiHopChain_StillReturns200()
    {
        // Asserts only that a multi-hop X-Forwarded-For chain does not break the request.
        // It does NOT observe which hop was trusted, so it cannot demonstrate ForwardLimit = 1.
        // The "only one hop is trusted" assertion lives in ForwardedHeadersBehaviourTests.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(
            "X-Forwarded-For",
            "203.0.113.42, 198.51.100.7, 10.0.0.5");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}