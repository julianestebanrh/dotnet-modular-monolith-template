using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration tests for the security-headers middleware wired into the pipeline.
/// REQ-SH-01 (OWASP baseline headers on every response) and
/// REQ-SH-02 (CSP report-only in Development, enforced elsewhere).
///
/// SCOPE WARNING — two behaviours are NOT covered here:
///
///   - HSTS emission. NetEscapades only emits Strict-Transport-Security over HTTPS, and the
///     in-process HttpClient speaks HTTP, so no test observes that header on a real response.
///     The unit suite asserts the policy COLLECTION contains an HSTS policy, which is a different
///     claim: it shows the policy was configured, not that the middleware emits the header.
///   - Enforced CSP. Every test runs in the Development environment, so only the report-only
///     variant is ever observed. No test boots the app as Production or Staging to confirm
///     Content-Security-Policy is emitted instead of Content-Security-Policy-Report-Only.
///
/// Covering either requires a separate WebApplicationFactory — one with an HTTPS test server,
/// one with ASPNETCORE_ENVIRONMENT set to Production. The other three baseline headers ARE
/// genuinely observed on real responses below.
/// </summary>
[Collection("Integration")]
public sealed class SecurityHeadersMiddlewareTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task AnyResponse_IncludesXContentTypeOptions()
    {
        var response = await _client.GetAsync("/health/live");

        response.Headers.GetValues("X-Content-Type-Options")
            .Should().ContainSingle()
            .Which.Should().Be("nosniff");
    }

    [Fact]
    public async Task AnyResponse_IncludesXFrameOptions()
    {
        var response = await _client.GetAsync("/health/live");

        response.Headers.GetValues("X-Frame-Options")
            .Should().ContainSingle()
            .Which.Should().Be("DENY");
    }

    [Fact]
    public async Task AnyResponse_IncludesReferrerPolicy()
    {
        var response = await _client.GetAsync("/health/live");

        response.Headers.GetValues("Referrer-Policy")
            .Should().ContainSingle()
            .Which.Should().Be("no-referrer");
    }

    [Fact]
    public async Task DevelopmentResponse_UsesContentSecurityPolicyReportOnly()
    {
        // REQ-SH-02: the integration test fixture sets ASPNETCORE_ENVIRONMENT=Development
        // by default — verify CSP is report-only (does not block iteration).
        var response = await _client.GetAsync("/health/live");

        response.Headers.Contains("Content-Security-Policy-Report-Only").Should().BeTrue();
        response.Headers.Contains("Content-Security-Policy").Should().BeFalse();
    }

    [Fact]
    public async Task ErrorResponse_AlsoCarriesBaselineHeaders()
    {
        // REQ-SH-01: error responses MUST carry the baseline headers too.
        // Use an endpoint that returns 404 to verify error-path coverage.
        var response = await _client.GetAsync("/this-route-does-not-exist");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        response.Headers.GetValues("X-Frame-Options").Single().Should().Be("DENY");
        response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
    }
}