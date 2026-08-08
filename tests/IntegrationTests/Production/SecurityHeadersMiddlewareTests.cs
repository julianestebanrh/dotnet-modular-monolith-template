using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration tests for the security-headers middleware wired into the pipeline.
/// REQ-SH-01 (OWASP baseline headers on every response) and
/// REQ-SH-02 (CSP report-only in Development, enforced elsewhere).
///
/// Note on HSTS: NetEscapades only emits Strict-Transport-Security on HTTPS responses
/// (HSTS is meaningless over HTTP — the browser would ignore it). The tests below
/// use the in-process HttpClient which speaks HTTP, so HSTS is verified via the
/// unit test suite instead. The other three baseline headers ARE sent on HTTP.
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