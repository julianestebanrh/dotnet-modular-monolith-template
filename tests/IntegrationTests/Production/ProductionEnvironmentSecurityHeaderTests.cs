using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Closes REQ-SH-02 gap: the production environment's ENFORCED
/// <c>Content-Security-Policy</c> is asserted nowhere else in the suite because
/// every other test boots the host in Development, where CSP is report-only.
///
/// The shared <see cref="IntegrationTestFixture"/> is Development-only by design
/// (it owns 59 other tests across the Integration collection), so this class
/// uses its own <see cref="ProductionEnvironmentFixture"/> on a separate xUnit
/// collection. A bug in this factory's environment wiring cannot affect any
/// other test.
/// </summary>
[Collection("MiddlewareBehaviour.ProductionEnvironment")]
public sealed class ProductionEnvironmentSecurityHeaderTests(ProductionEnvironmentFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task ProductionResponse_EnforcesContentSecurityPolicy_AndNotReportOnly()
    {
        // REQ-SH-02: in any non-Development environment the CSP MUST be enforced
        // (Content-Security-Policy), not report-only. Browsers will refuse to
        // render violations, which is exactly the point in production.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("Content-Security-Policy").Should().BeTrue(
            "Production MUST emit the enforced Content-Security-Policy header");
        response.Headers.Contains("Content-Security-Policy-Report-Only").Should().BeFalse(
            "Production MUST NOT emit the report-only variant");
    }

    [Fact]
    public async Task ProductionResponse_StillCarriesBaselineHeaders()
    {
        // REQ-SH-01: baseline headers apply in every environment; switching to
        // Production must not silently drop them.
        var response = await _client.GetAsync("/health/live");

        response.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        response.Headers.GetValues("X-Frame-Options").Single().Should().Be("DENY");
        response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
    }

    [Fact]
    public async Task ProductionResponse_CspPayload_NamesExpectedSources()
    {
        // A CSP is only as useful as what it actually restricts. Pin the policy
        // directives so a future refactor that drops one will fail this test
        // before it ships.
        var response = await _client.GetAsync("/health/live");

        var csp = response.Headers.GetValues("Content-Security-Policy").Single();

        csp.Should().Contain("default-src 'self'",
            "default-src MUST restrict to same-origin scripts/styles/etc.");
        csp.Should().Contain("object-src 'none'",
            "object-src MUST be locked down — plugins are an attack surface");
        csp.Should().Contain("frame-ancestors 'none'",
            "frame-ancestors MUST prevent clickjacking via iframes");
    }
}
