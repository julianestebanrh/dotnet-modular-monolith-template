using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// GAP 2 — HSTS emission. NetEscapades' <c>AddStrictTransportSecurityMaxAgeIncludeSubDomains</c>
/// only emits <c>Strict-Transport-Security</c> when <c>HttpRequest.IsHttps</c> is true. The
/// in-process <see cref="HttpClient"/> speaks plain HTTP, so a naive probe would always
/// see no header — and that is the situation the suite was stuck in until now.
///
/// WebApplicationFactory's TestServer uses an in-memory transport. There is no built-in way
/// to make it terminate real TLS — the standard workaround is to drive the request through
/// the production forwarded-headers middleware by sending <c>X-Forwarded-Proto: https</c>
/// from a trusted source (127.0.0.1). That is exactly how a TLS-terminating reverse proxy
/// would feed the API in production, so it tests the same code path that production traffic
/// uses: the proxy terminates TLS, sets <c>X-Forwarded-Proto: https</c>, and the API sees a
/// request with <c>IsHttps = true</c>. If this approach ever stopped working (e.g. the
/// policy started requiring a real TLS handshake), the tests below would fail and the
/// scope warning would need to be revised.
///
/// SCOPE WARNING — HSTS excludes localhost / 127.0.0.1 / [::1] by design
/// (NetEscapades' <c>StrictTransportSecurityHeaderExtensions</c> ships a hardcoded
/// <c>_excludedHosts</c> list containing those three loopback identifiers — see
/// https://github.com/andrewlock/NetEscapades.AspNetCore.SecurityHeaders/blob/master/src/
/// NetEscapades.AspNetCore.SecurityHeaders/Headers/StrictTransportSecurityHeaderExtensions.cs).
/// These tests therefore send <c>Host: example.test</c> on every request so the HSTS
/// policy's exclusion list does not silently swallow the assertion. This is purely
/// a workaround for the package's hardcoded list — it does not weaken coverage of the
/// production behaviour, because the production request never carries
/// <c>Host: localhost</c> anyway.
/// </summary>
[Collection("MiddlewareBehaviour.TrustedProxy")]
public sealed class HstsEmissionTests(TrustedProxyFixture fixture)
{
    private const string NonExcludedHost = "api.example.test";

    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task PlainHttpRequest_DoesNotEmitHsts()
    {
        // No X-Forwarded-Proto header → middleware leaves Request.Scheme = "http" →
        // NetEscapades' HSTS policy correctly skips emitting Strict-Transport-Security.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = NonExcludedHost;
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("Strict-Transport-Security").Should().BeFalse(
            "a plain HTTP request must never carry HSTS");
    }

    [Fact]
    public async Task RequestMarkedHttpsViaForwardedHeaders_EmitsHsts()
    {
        // Behind a TLS-terminating proxy, the forwarded-headers middleware rewrites
        // Request.Scheme = "https", which makes HttpRequest.IsHttps return true,
        // which is the condition NetEscapades' HSTS policy checks. If the
        // implementation dropped the HSTS policy from the policy collection, this
        // test would fail.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = NonExcludedHost;
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("Strict-Transport-Security").Should().BeTrue(
            "when Request.Scheme is rewritten to https via the forwarded-headers " +
            "middleware, NetEscapades' HSTS policy MUST emit Strict-Transport-Security");

        var hsts = response.Headers.GetValues("Strict-Transport-Security").Single();
        hsts.Should().Contain("max-age=",
            "HSTS MUST include a max-age directive — that is the whole point of the header");
        hsts.Should().Contain("includeSubDomains",
            "the configured policy is HSTS-MaxAge + includeSubDomains; both directives " +
            "must reach the response");
    }
}
