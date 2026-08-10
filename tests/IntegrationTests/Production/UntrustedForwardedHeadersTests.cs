using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Covers REQ-FH-01 in its "untrusted source" branch — a request from an IP
/// that is NOT in <c>ForwardedHeadersOptions.KnownProxies</c> or
/// <c>ForwardedHeadersOptions.KnownIPNetworks</c> MUST have its
/// <c>X-Forwarded-For</c> header ignored, leaving <c>Connection.RemoteIpAddress</c>
/// at the transport-level source.
///
/// SCOPE NOTE on the test-host loopback source:
/// <see cref="WebApplicationFactory"/>'s in-process TestServer delivers
/// requests with a null transport source IP; the
/// <see cref="TestProbeStartupFilter"/> initialises it to <c>127.0.0.1</c> so
/// tests have a deterministic value. The fixture deliberately configures the
/// trusted-proxy list as <c>[10.0.0.1]</c> — a non-loopback IP — so the source
/// IP at forwarded-headers time (127.0.0.1) is NOT in the trusted list. If a
/// regression reverted either the framework-default-clear on
/// <c>KnownIPNetworks</c> or the per-config entry on <c>KnownProxies</c>, this
/// test would observe <c>203.0.113.42</c> on the response (the forwarded IP)
/// instead of <c>127.0.0.1</c>.
///
/// This fixture covers the framework's per-source allowlist behaviour (the
/// middleware IS registered; the request comes from a source that is NOT in
/// the trusted list). The complementary scenario — no trusted proxy at all —
/// is covered by <see cref="UnconfiguredForwardedHeadersTests"/>: with the
/// fail-closed contract, an empty allowlist now means "middleware is not
/// registered" (Layer 2 of the fix), so the rejection path is reachable via
/// a different mechanism (no rewrite at all) rather than via the framework's
/// own source-IP check.
/// </summary>
[Collection("MiddlewareBehaviour.UntrustedProxy")]
public sealed class UntrustedForwardedHeadersTests(UntrustedProxyFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    private static string ReadResolvedRemoteIp(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("X-Test-RemoteIp", out var values).Should().BeTrue(
            "the test probe middleware MUST stamp every response with X-Test-RemoteIp");
        return values!.Single();
    }

    [Fact]
    public async Task NoForwardedHeaders_RemoteIpAddressIsLoopback()
    {
        // Sanity check: with no XFF header the middleware cannot rewrite the
        // source IP, so RemoteIpAddress stays at the transport-level loopback.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("127.0.0.1",
            "TestServer delivers in-process requests with a null source IP; " +
            "the test probe middleware initialises it to 127.0.0.1");
    }

    [Fact]
    public async Task ForgedXForwardedFor_FromUntrustedLoopbackSource_IsIgnored()
    {
        // REQ-FH-01: a forged X-Forwarded-For from any source that is NOT in
        // the configured trusted-proxy list MUST be ignored. The fixture
        // pins the trusted proxy to 10.0.0.1, and the test probe sets the
        // source IP to 127.0.0.1 (loopback), so the middleware sees an
        // untrusted source. If a regression caused 127.0.0.0/8 to be trusted
        // (e.g. by removing options.KnownIPNetworks.Clear() in
        // BuildForwardedHeadersOptions), this test would observe the
        // forwarded IP 203.0.113.42 on the response — because 127.0.0.1
        // would match the framework-default 127.0.0.0/8 entry and the
        // middleware would honour the spoofed XFF.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.42");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ReadResolvedRemoteIp(response).Should().Be("127.0.0.1",
            "the source IP 127.0.0.1 is NOT in KnownProxies (which only " +
            "contains 10.0.0.1) and the production code MUST clear the " +
            "framework default KnownIPNetworks (127.0.0.0/8) so a forged " +
            "X-Forwarded-For cannot be honoured from a loopback source");
    }
}
