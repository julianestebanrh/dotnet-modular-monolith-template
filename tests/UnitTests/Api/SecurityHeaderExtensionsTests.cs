using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using ModularMonolith.Api.Extensions;
using NetEscapades.AspNetCore.SecurityHeaders.Headers;
using NetEscapades.AspNetCore.SecurityHeaders.Infrastructure;

namespace ModularMonolith.UnitTests.Api;

/// <summary>
/// Unit tests for <see cref="SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy"/>.
/// REQ-SH-01 (OWASP baseline headers), REQ-SH-02 (env-sensitive CSP),
/// and REQ-SH-03 (HSTS hardening: preload + pinned 2-year max-age, excluded from Development).
///
/// The <see cref="HeaderPolicyCollection"/> is itself an
/// <c>IReadOnlyDictionary&lt;string, IHeaderPolicy&gt;</c> whose keys are the HTTP
/// header names — so most of these tests assert that each header was CONFIGURED, by
/// checking dictionary keys. They do not prove any header is actually emitted on a response.
///
/// HSTS VALUE assertion: <see cref="BuildPolicy_Production_HstsHeaderValue_ContainsPreloadAndPinnedMaxAge"/>
/// drives the policy through a fake <see cref="HttpContext"/> with <c>Request.IsHttps = true</c>
/// and reads back the header value from <see cref="CustomHeadersResult"/>. This pins
/// <c>max-age=63072000</c> (2 years — the value hstspreload.org recommends for durable
/// preload-list membership) and the <c>preload</c> directive at the unit level, closing
/// the "silent max-age regression" gap that the security audit called out.
///
/// SCOPE WARNING: the integration suite observes real response headers for
/// X-Content-Type-Options, X-Frame-Options and Referrer-Policy only. Strict-Transport-Security
/// and the enforced (non-report-only) CSP are asserted NOWHERE against a real response — see the
/// scope warning on SecurityHeadersMiddlewareTests. Configuration presence is the entire proof
/// for those two. (HSTS VALUE assertions live in this unit suite — see above.)
/// </summary>
public sealed class SecurityHeaderExtensionsTests
{
    private static HostEnv Env(string name) => new(name);

    [Fact]
    public void BuildPolicy_Production_IncludesHsts()
    {
        // REQ-SH-01 / REQ-SH-03: HSTS MUST be present on every HTTP response in non-Development.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        policy.Keys.Should().Contain("Strict-Transport-Security");
    }

    [Fact]
    public void BuildPolicy_Production_HstsHeaderValue_ContainsPreloadAndPinnedMaxAge()
    {
        // REQ-SH-03: the HSTS header VALUE (not just its key presence) MUST include the
        // `preload` directive and a pinned max-age of 63072000 (2 years). Driving the
        // policy through a fake HTTPS context proves the value NetEscapades would emit,
        // without depending on a full WebApplicationFactory. If a future NetEscapades
        // upgrade silently lowered max-age or dropped preload, this test fails — closing
        // the "silent max-age regression" gap.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        var httpContext = new DefaultHttpContext
        {
            Request =
            {
                Host = HostString.FromUriComponent("api.example.test"),
                Scheme = "https",
            },
        };
        httpContext.Request.IsHttps.Should().BeTrue(
            "the test setup must produce an HTTPS request, otherwise NetEscapades' HSTS policy skips emission");

        var result = new CustomHeadersResult();
        foreach (var headerPolicy in policy.Values)
        {
            headerPolicy.Apply(httpContext, result);
        }

        result.SetHeaders.Should().ContainKey("Strict-Transport-Security",
            "Production MUST add an HSTS policy that emits Strict-Transport-Security over HTTPS");
        var hsts = result.SetHeaders["Strict-Transport-Security"];

        hsts.Should().Contain("max-age=63072000",
            "max-age MUST be pinned to 63072000 (2 years) — hstspreload.org's recommended value for " +
            "durable preload-list membership. A future upgrade that lowers the default will fail here.");
        hsts.Should().Contain("includeSubDomains");
        hsts.Should().Contain("preload",
            "the policy MUST emit the `preload` directive so the site is eligible for browser " +
            "HSTS-preload lists (the strongest protection against a stripped first-request-over-HTTP attack)");
    }

    [Fact]
    public void BuildPolicy_Production_IncludesXContentTypeOptions()
    {
        // REQ-SH-01: X-Content-Type-Options MUST be configured.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        policy.Keys.Should().Contain("X-Content-Type-Options");
    }

    [Fact]
    public void BuildPolicy_Production_IncludesXFrameOptions()
    {
        // REQ-SH-01: X-Frame-Options MUST be configured.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        policy.Keys.Should().Contain("X-Frame-Options");
    }

    [Fact]
    public void BuildPolicy_Production_IncludesReferrerPolicy()
    {
        // REQ-SH-01: Referrer-Policy MUST be configured.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        policy.Keys.Should().Contain("Referrer-Policy");
    }

    // ── REQ-SH-02: Environment-sensitive CSP ────────────────────────────────

    [Fact]
    public void BuildPolicy_Production_EnforcesContentSecurityPolicy()
    {
        // REQ-SH-02: in Production, Content-Security-Policy MUST be present
        // (browser enforcement ON) and the report-only variant MUST NOT be present.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        policy.Keys.Should().Contain("Content-Security-Policy");
        policy.Keys.Should().NotContain("Content-Security-Policy-Report-Only");
    }

    [Fact]
    public void BuildPolicy_Development_UsesContentSecurityPolicyReportOnly()
    {
        // REQ-SH-02: in Development, CSP MUST be report-only (does not block)
        // and the enforced header MUST NOT be present.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Development));

        policy.Keys.Should().Contain("Content-Security-Policy-Report-Only");
        policy.Keys.Should().NotContain("Content-Security-Policy");
    }

    [Fact]
    public void BuildPolicy_Development_ExcludesHsts()
    {
        // REQ-SH-03: HSTS MUST be excluded from Development, matching ASP.NET Core's own
        // UseHsts() convention. The rationale: a dev machine that ever gets fed
        // X-Forwarded-Proto: https (e.g. behind a local reverse proxy) would have its
        // browser cache the HSTS directive for the FULL max-age, potentially locking
        // that developer out of plain-HTTP local development for months. The other
        // baseline headers (X-Content-Type-Options, X-Frame-Options, Referrer-Policy)
        // have no HSTS-style caching risk and remain unconditional — see the companion
        // test BuildPolicy_Development_StillIncludesNonHstsBaselineHeaders.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Development));

        policy.Keys.Should().NotContain("Strict-Transport-Security",
            "HSTS MUST NOT be added to the policy collection in Development — the browser would " +
            "cache the directive for up to max-age seconds, locking the developer out of plain-HTTP " +
            "local dev if a request was ever rewritten to https");
    }

    [Fact]
    public void BuildPolicy_Development_StillIncludesNonHstsBaselineHeaders()
    {
        // REQ-SH-01 (refined): the non-HSTS OWASP baseline headers have no caching risk
        // and apply in every environment, even when CSP is report-only.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Development));

        policy.Keys.Should().Contain("X-Content-Type-Options");
        policy.Keys.Should().Contain("X-Frame-Options");
        policy.Keys.Should().Contain("Referrer-Policy");
    }

    [Fact]
    public void BuildPolicy_Staging_EnforcesContentSecurityPolicy()
    {
        // Anything that is not Development MUST enforce CSP — Staging is a pre-prod
        // environment that should mirror production behavior.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env("Staging"));

        policy.Keys.Should().Contain("Content-Security-Policy");
        policy.Keys.Should().NotContain("Content-Security-Policy-Report-Only");
    }

    [Fact]
    public void BuildPolicy_Staging_IncludesHsts()
    {
        // REQ-SH-03: HSTS applies in every non-Development environment. Staging is a
        // pre-prod environment that should mirror production behavior, so HSTS MUST
        // be present here too.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env("Staging"));

        policy.Keys.Should().Contain("Strict-Transport-Security");
    }

    private sealed class HostEnv : IHostEnvironment
    {
        public HostEnv(string env) { EnvironmentName = env; }
        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "ModularMonolith.Api";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
