using Microsoft.Extensions.Hosting;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Pure, environment-sensitive scheme validator for <see cref="AppSettings.BaseUrl"/>.
///
/// REQ-BURL-01 — the URL is embedded in password-reset and email-confirmation emails.
/// An http:// BaseUrl in Production would email those one-time tokens over plaintext
/// HTTP, leaking them to anyone on the network path. Non-Production environments
/// (Development, Staging, Docker, Testing) keep http:// working for local iteration.
///
/// Mirrors the <c>ForwardedHeadersExtensions.DecideAction</c> fail-closed contract:
///   • configured (https) → OK regardless of environment
///   • unconfigured / http + Production → fail-fast
///   • unconfigured / http + other env → no-op (warn-only philosophy; not enforced
///     here because there is no equivalent warning surface for BaseUrl)
///
/// Extracted as a static, dependency-free predicate so the unit test exercises the
/// gate without spinning up an entire <c>WebApplication</c> + <c>ValidateOnStart</c>
/// pipeline — the integration test in
/// <c>tests/IntegrationTests/Identity/AppSettingsHttpsStartupValidationTests.cs</c>
/// covers the end-to-end OptionsBuilder wiring.
/// </summary>
public static class AppSettingsSchemeValidator
{
    /// <summary>
    /// Returns <c>true</c> when <paramref name="settings"/>.<see cref="AppSettings.BaseUrl"/>
    /// is acceptable in the current environment, <c>false</c> when the host MUST
    /// refuse to start. Non-Production environments always return <c>true</c>;
    /// Production requires an absolute <c>https://</c> URI.
    /// </summary>
    public static bool IsValidHttpsInProduction(AppSettings settings, IHostEnvironment environment)
    {
        // Non-Production: scheme is not enforced. Local iteration with http://localhost
        // keeps working without a TLS terminator. Mirrors the "warn-only" branch of
        // ForwardedHeadersExtensions.DecideAction.
        if (!environment.IsProduction())
            return true;

        // Production: BaseUrl MUST be an absolute https:// URI. Uri.TryCreate with
        // UriKind.Absolute ensures the operator has spelled out the scheme — a
        // relative hostname like "prod.example.com" is rejected.
        return Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps;
    }
}