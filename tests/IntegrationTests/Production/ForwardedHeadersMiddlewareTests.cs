using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Smoke tests for the forwarded-headers middleware wired as the FIRST pipeline step.
///
/// SCOPE WARNING — read before trusting these tests:
/// every test here asserts only that the request returns 200. That proves the pipeline does not
/// crash when X-Forwarded-For is present. It does NOT prove any of the following, none of which
/// is currently covered anywhere in the suite:
///
///   - that RemoteIpAddress is left untouched for an untrusted source (REQ-FH-01)
///   - that RemoteIpAddress IS rewritten for a request from a configured trusted proxy
///   - that ForwardLimit = 1 actually stops at one hop (REQ-FH-02) — a 200 is indistinguishable
///     between ForwardLimit 1, ForwardLimit 3, and the middleware being absent entirely
///   - that the rate limiter partitions on the forwarded client IP
///
/// The fixture also configures no KnownProxies/KnownNetworks and sets PermitLimit to 10000, so
/// neither trusted-proxy rewriting nor rate-limit partitioning can be observed from here at all.
///
/// Proving those requires a test host that can read HttpContext.Connection.RemoteIpAddress —
/// for example a probe endpoint registered in a dedicated WebApplicationFactory that echoes the
/// resolved IP back. Until that exists, treat forwarded-headers behaviour as verified by source
/// inspection of ForwardedHeadersExtensions, not by these tests.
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
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(
            "X-Forwarded-For",
            "203.0.113.42, 198.51.100.7, 10.0.0.5");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}