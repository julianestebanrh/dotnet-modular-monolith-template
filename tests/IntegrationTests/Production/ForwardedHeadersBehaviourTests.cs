using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Covers REQ-FH-01 / REQ-FH-02 in their "trusted proxy" branches. The
/// original <see cref="ForwardedHeadersMiddlewareTests"/> only asserted that
/// requests returned 200, which is indistinguishable from the middleware being
/// absent. These tests read the <c>X-Test-RemoteIp</c> response header (set by
/// <see cref="TestProbeStartupFilter"/>) which carries the resolved
/// <c>HttpContext.Connection.RemoteIpAddress</c> after the forwarded-headers
/// middleware has run — making the middleware's actual decision observable
/// from outside.
///
/// The complementary "untrusted source" scenario (XFF from a non-trusted IP
/// MUST be ignored) lives in <see cref="UntrustedForwardedHeadersTests"/>
/// because it needs a fixture with no trusted-proxy configuration.
/// </summary>
[Collection("MiddlewareBehaviour.TrustedProxy")]
public sealed class ForwardedHeadersBehaviourTests(TrustedProxyFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    private static string ReadResolvedRemoteIp(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("X-Test-RemoteIp", out var values).Should().BeTrue(
            "the test probe middleware MUST stamp every response with X-Test-RemoteIp");
        return values!.Single();
    }

    private static string ReadResolvedScheme(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("X-Test-Scheme", out var values).Should().BeTrue(
            "the test probe middleware MUST stamp every response with X-Test-Scheme");
        return values!.Single();
    }

    [Fact]
    public async Task NoForwardedHeaders_RemoteIpAddressIsLoopback()
    {
        // Sanity check: the test probe middleware initialises the connection to
        // 10.0.0.5 (TestServer ships a null source IP), and the forwarded-headers
        // middleware has nothing to rewrite, so the resolved RemoteIpAddress
        // MUST equal the probe's configured value.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("10.0.0.5",
            "TestServer delivers in-process requests with a null source IP; " +
            "the test probe middleware initialises it to 10.0.0.5 so the " +
            "trusted-proxy configuration can recognise the in-process client");
    }

    [Fact]
    public async Task TrustedProxy_WithXForwardedFor_RewritesRemoteIpAddress()
    {
        // REQ-FH-01: when the source IS a configured trusted proxy, the
        // forwarded IP MUST replace the proxy's transport-level address.
        // The TrustedProxyFixture puts 127.0.0.1 in KnownProxies, so the
        // middleware should accept X-Forwarded-For and rewrite to 203.0.113.42.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.42");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("203.0.113.42",
            "with 127.0.0.1 in KnownProxies, X-Forwarded-For MUST be honoured");
    }

    [Fact]
    public async Task TrustedProxy_WithMultiHopChain_OnlyFirstHopIsApplied()
    {
        // REQ-FH-02: ForwardLimit = 1. ASP.NET Core's forwarded-headers
        // middleware processes X-Forwarded-For right-to-left and stops after
        // ForwardLimit entries — see
        // https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer
        // ("Forwarded headers middleware processes headers in reverse order from right
        // to left. If the default value (1) is used, only the rightmost value from the
        // headers is processed unless the value of ForwardLimit is increased.").
        // For the chain "client, p1, p2" with ForwardLimit = 1 the middleware takes
        // only the rightmost entry (p2 = 10.0.0.5). If a future change relaxed the
        // limit, this test would observe the next hop (198.51.100.7) or ultimately
        // the original client (203.0.113.42) — so the assertion is the strongest
        // disambiguator between ForwardLimit = 1 and anything ≥ 2.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(
            "X-Forwarded-For",
            "203.0.113.42, 198.51.100.7, 10.0.0.5");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("10.0.0.5",
            "ForwardLimit = 1 processes only the rightmost XFF entry; if the limit were " +
            "raised to 2 or more the result would be 198.51.100.7 (or 203.0.113.42 with " +
            "limit ≥ 3) — so the exact '10.0.0.5' here is what proves the single-hop cap");
    }

    [Fact]
    public async Task TrustedProxy_WithXForwardedProto_RewritesRequestScheme()
    {
        // Behind a TLS-terminating proxy, X-Forwarded-Proto rewrites
        // Request.Scheme so Request.IsHttps returns true for downstream
        // middleware (rate limiter, security headers). This is the same
        // mechanism that enables HSTS emission over the test host.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedScheme(response).Should().Be("https",
            "with 127.0.0.1 in KnownProxies, X-Forwarded-Proto: https MUST " +
            "rewrite Request.Scheme so downstream middleware sees HTTPS");
    }
}
