using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using NetEscapades.AspNetCore.SecurityHeaders;

namespace ModularMonolith.Api.Extensions;

/// <summary>
/// Security headers middleware for OWASP-aligned baseline headers and
/// environment-sensitive Content Security Policy.
/// REQ-SH-01 (baseline headers), REQ-SH-02 (CSP report-only in Development, enforced elsewhere),
/// and REQ-SH-03 (HSTS hardening: <c>preload</c> + pinned 2-year <c>max-age</c>, excluded from
/// Development to match ASP.NET Core's own <c>UseHsts()</c> convention).
///
/// CSP MUST NOT be report-only in non-Development environments — pre-prod (Staging)
/// must mirror production behavior so policy bugs surface before user traffic hits.
///
/// HSTS MUST NOT be configured in Development: a dev machine that ever receives
/// <c>X-Forwarded-Proto: https</c> (plausible behind a local reverse proxy) would have
/// its browser cache the directive for the FULL max-age — up to 2 years — locking
/// that developer out of plain-HTTP local development. The other baseline headers
/// (X-Content-Type-Options, X-Frame-Options, Referrer-Policy) have no HSTS-style
/// caching risk and remain unconditional.
/// </summary>
internal static class SecurityHeaderExtensions
{
    /// <summary>
    /// Pinned HSTS <c>max-age</c> in seconds. 2 years is the value hstspreload.org
    /// recommends for durable preload-list membership. Pinning it (instead of relying
    /// on NetEscapades' default) means a future package upgrade that lowers the default
    /// cannot silently regress our submission eligibility — a unit + integration test
    /// assert this exact value.
    /// </summary>
    private const int HstsMaxAgeInSeconds = 63_072_000; // 2 * 365 * 24 * 60 * 60

    /// <summary>
    /// Builds the <see cref="HeaderPolicyCollection"/> applied to every response.
    /// Exposed for unit testing — production callers should use
    /// <see cref="UseProductionSecurityHeaders"/> instead.
    /// </summary>
    public static HeaderPolicyCollection BuildProductionSecurityHeaderPolicy(IHostEnvironment env)
    {
        var policy = new HeaderPolicyCollection()
            .AddContentTypeOptionsNoSniff()
            .AddFrameOptionsDeny()
            .AddReferrerPolicyNoReferrer();

        if (env.IsDevelopment())
        {
            // CSP report-only in Development — do NOT block iteration. Browser surfaces
            // violations in devtools without refusing to render. HSTS is deliberately
            // excluded (see class summary).
            policy.AddContentSecurityPolicyReportOnly(builder =>
            {
                builder.AddDefaultSrc().Self();
                builder.AddObjectSrc().None();
                builder.AddFormAction().Self();
                builder.AddFrameAncestors().None();
                builder.AddBaseUri().Self();
            });
        }
        else
        {
            // Enforced CSP in every non-Development environment (Staging, Production, …).
            policy.AddContentSecurityPolicy(builder =>
            {
                builder.AddDefaultSrc().Self();
                builder.AddObjectSrc().None();
                builder.AddFormAction().Self();
                builder.AddFrameAncestors().None();
                builder.AddBaseUri().Self();
            });

            // REQ-SH-03: HSTS only in non-Development environments. Preload + pinned
            // 2-year max-age makes the site eligible for browser HSTS-preload lists
            // (the strongest protection against a stripped first-request-over-HTTP
            // attack) AND durable list membership.
            policy.AddStrictTransportSecurityMaxAgeIncludeSubDomainsAndPreload(
                maxAgeInSeconds: HstsMaxAgeInSeconds);
        }

        return policy;
    }

    /// <summary>
    /// Adds <c>UseSecurityHeaders(policy)</c> to the pipeline. Designed to be wired
    /// after <c>UseForwardedHeaders</c> and before <c>UseResponseCompression</c> so
    /// error responses also carry the headers.
    /// </summary>
    public static IApplicationBuilder UseProductionSecurityHeaders(
        this WebApplication app,
        IHostEnvironment env)
    {
        var policy = BuildProductionSecurityHeaderPolicy(env);
        return app.UseSecurityHeaders(policy);
    }
}