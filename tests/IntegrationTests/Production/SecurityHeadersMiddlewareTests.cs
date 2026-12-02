using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration tests for the security-headers middleware wired into the pipeline.
/// REQ-SH-01 (OWASP baseline headers on every response) and
/// REQ-SH-02 (CSP report-only in Development, enforced elsewhere).
///
/// SCOPE WARNING — one behaviour is NOT covered here:
///
///   - HSTS emission. NetEscapades only emits Strict-Transport-Security over HTTPS, and the
///     in-process HttpClient speaks HTTP, so no test in this class observes that header on
///     a real response. The unit suite asserts the policy COLLECTION contains an HSTS
///     policy (configuration presence). Emission IS observed in
///     <see cref="HstsEmissionTests"/>, which uses a dedicated factory that drives
///     X-Forwarded-Proto through the production forwarded-headers middleware to flip the
///     scheme to https — see that file for the technical rationale.
///
/// The enforced (Production) CSP variant used to live in this gap too; it is now covered by
/// <see cref="ProductionEnvironmentSecurityHeaderTests"/> in the
/// MiddlewareBehaviour.ProductionEnvironment collection.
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
        // An anonymous request to an unmatched route is rejected by the deny-by-default fallback policy (401).
        var response = await _client.GetAsync("/this-route-does-not-exist");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        response.Headers.GetValues("X-Frame-Options").Single().Should().Be("DENY");
        response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
    }
}