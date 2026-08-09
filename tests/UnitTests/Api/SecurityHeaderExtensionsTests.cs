using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using ModularMonolith.Api.Extensions;
using NetEscapades.AspNetCore.SecurityHeaders;

namespace ModularMonolith.UnitTests.Api;

/// <summary>
/// Unit tests for <see cref="SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy"/>.
/// REQ-SH-01 (OWASP baseline headers) and REQ-SH-02 (env-sensitive CSP).
///
/// The <see cref="HeaderPolicyCollection"/> is itself an
/// <c>IReadOnlyDictionary&lt;string, IHeaderPolicy&gt;</c> whose keys are the HTTP
/// header names — so these tests assert that each header was CONFIGURED, by checking
/// dictionary keys. They do not prove any header is actually emitted on a response.
///
/// SCOPE WARNING: the integration suite observes real response headers for
/// X-Content-Type-Options, X-Frame-Options and Referrer-Policy only. Strict-Transport-Security
/// and the enforced (non-report-only) CSP are asserted NOWHERE against a real response — see the
/// scope warning on SecurityHeadersMiddlewareTests. Configuration presence is the entire proof
/// for those two.
/// </summary>
public sealed class SecurityHeaderExtensionsTests
{
    private static HostEnv Env(string name) => new(name);

    [Fact]
    public void BuildPolicy_Production_IncludesHsts()
    {
        // REQ-SH-01: HSTS MUST be present on every HTTP response.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Production));

        policy.Keys.Should().Contain("Strict-Transport-Security");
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
    public void BuildPolicy_Development_StillIncludesAllBaselineHeaders()
    {
        // REQ-SH-01: OWASP baseline headers apply in every environment,
        // even when CSP is report-only.
        var policy = SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy(Env(Environments.Development));

        policy.Keys.Should().Contain("Strict-Transport-Security");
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

    private sealed class HostEnv : IHostEnvironment
    {
        public HostEnv(string env) { EnvironmentName = env; }
        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "ModularMonolith.Api";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}