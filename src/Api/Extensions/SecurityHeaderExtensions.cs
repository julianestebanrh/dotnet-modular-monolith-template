using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using NetEscapades.AspNetCore.SecurityHeaders;

namespace ModularMonolith.Api.Extensions;

/// <summary>
/// Security headers middleware for OWASP-aligned baseline headers and
/// environment-sensitive Content Security Policy.
/// REQ-SH-01 (baseline headers) and REQ-SH-02 (CSP report-only in Development, enforced elsewhere).
///
/// CSP MUST NOT be report-only in non-Development environments — pre-prod (Staging)
/// must mirror production behavior so policy bugs surface before user traffic hits.
/// </summary>
internal static class SecurityHeaderExtensions
{
    /// <summary>
    /// Builds the <see cref="HeaderPolicyCollection"/> applied to every response.
    /// Exposed for unit testing — production callers should use
    /// <see cref="UseProductionSecurityHeaders"/> instead.
    /// </summary>
    public static HeaderPolicyCollection BuildProductionSecurityHeaderPolicy(IHostEnvironment env)
    {
        var policy = new HeaderPolicyCollection()
            .AddStrictTransportSecurityMaxAgeIncludeSubDomains()
            .AddContentTypeOptionsNoSniff()
            .AddFrameOptionsDeny()
            .AddReferrerPolicyNoReferrer();

        if (env.IsDevelopment())
        {
            // Report-only in Development — do NOT block iteration. Browser surfaces violations
            // in devtools without refusing to render.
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