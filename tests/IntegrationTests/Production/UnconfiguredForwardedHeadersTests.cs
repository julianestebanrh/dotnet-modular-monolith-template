using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Closes the fail-closed contract gap introduced by the
/// forwarded-headers security fix: when no trusted proxy/network is configured,
/// the forwarded-headers middleware MUST NOT be registered at all (Layer 2),
/// and therefore a forged <c>X-Forwarded-For</c> MUST NOT rewrite
/// <c>Connection.RemoteIpAddress</c> (Layer 1).
///
/// Before the fix, an empty allowlist was the framework's way of saying
/// "trust every source" — a request from 127.0.0.1 could ship any
/// <c>X-Forwarded-For</c> it liked and the middleware would silently rewrite
/// the connection's source IP. The rate limiter, audit log, and lockout policy
/// all partition on <c>Connection.RemoteIpAddress</c>, so an attacker could
/// trivially bypass them by rotating the header.
/// </summary>
[Collection("MiddlewareBehaviour.UnconfiguredForwardedHeaders")]
public sealed class UnconfiguredForwardedHeadersTests(UnconfiguredForwardedHeadersFixture fixture)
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
    public async Task NoForwardedHeaders_RemoteIpAddressIsProbe()
    {
        // Sanity check: the test probe stamps 10.0.0.1 onto RemoteIpAddress and
        // there is no forwarded-headers middleware to rewrite it, so the
        // resolved value MUST equal the probe's configured value.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("10.0.0.1",
            "TestServer delivers in-process requests with a null source IP; " +
            "the test probe middleware initialises it to 10.0.0.1");
    }

    [Fact]
    public async Task ForgedXForwardedFor_DoesNotRewriteRemoteIpAddress()
    {
        // LAYER 1/2: when no trusted proxy is configured, the forwarded-headers
        // middleware is NOT registered. A forged X-Forwarded-For MUST leave
        // Connection.RemoteIpAddress at the transport-level probe value (10.0.0.1).
        // If a regression re-introduced the "empty allowlist means trust every
        // source" behaviour, the response would carry 203.0.113.42 instead of
        // 10.0.0.1 — the rate limiter would then partition on the spoofed IP and
        // be trivially bypassed by rotating the header.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.42");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("10.0.0.1",
            "no ForwardedHeaders:KnownProxies / KnownNetworks is configured, so the " +
            "forwarded-headers middleware MUST be unregistered; a forged X-Forwarded-For " +
            "therefore MUST NOT rewrite Connection.RemoteIpAddress away from the " +
            "transport-level probe value");
    }

    [Fact]
    public async Task ForgedXForwardedProto_DoesNotRewriteRequestScheme()
    {
        // LAYER 1/2 (companion): X-Forwarded-Proto is processed by the same middleware
        // as X-Forwarded-For, so the same unregistered-middleware guarantee applies.
        // A forged X-Forwarded-Proto: https MUST NOT change Request.Scheme — otherwise
        // HSTS / secure-cookie / IsHttps checks could be tricked into treating plain
        // HTTP as HTTPS.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedScheme(response).Should().NotBe("https",
            "no trusted proxy is configured, so the forwarded-headers middleware MUST be " +
            "unregistered; a forged X-Forwarded-Proto therefore MUST NOT rewrite " +
            "Request.Scheme to https");
    }

    [Fact]
    public async Task ForgedXForwardedForChain_DoesNotRewriteRemoteIpAddress()
    {
        // Even a multi-hop chain must be ignored when the middleware is unregistered.
        // This is the regression scenario a future contributor might overlook when
        // re-introducing the empty-allowlist behaviour — the test deliberately
        // includes a value that matches the probe (10.0.0.1) so any framework code
        // path that happens to "default trust" the probe value would still be
        // distinguishable from the expected "no rewrite at all" behaviour.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(
            "X-Forwarded-For",
            "203.0.113.42, 198.51.100.7, 10.0.0.1");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("10.0.0.1",
            "the forwarded-headers middleware MUST be unregistered when no trusted proxy " +
            "is configured, regardless of how many hops the forged X-Forwarded-For " +
            "chain contains");
    }
}
