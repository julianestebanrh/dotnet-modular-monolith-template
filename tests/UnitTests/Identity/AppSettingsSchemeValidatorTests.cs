using FluentAssertions;
using Microsoft.Extensions.Hosting;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using NSubstitute;

namespace ModularMonolith.UnitTests.Identity;

/// <summary>
/// Production-only https-scheme gate for <see cref="AppSettings.BaseUrl"/>.
///
/// REQ-BURL-01 — the URL is embedded in password-reset and email-confirmation emails;
/// an http:// BaseUrl in Production would leak those one-time tokens to anyone on the
/// network path. The validator follows the same philosophy as the forwarded-headers
/// fail-closed contract: trusted-configured → OK; missing + Production → fail-fast;
/// missing + other env → no-op. Non-Production keeps http working for local iteration.
///
/// Pre-existing non-empty check (<see cref="AppSettings.BaseUrl"/> required) is verified
/// separately at the OptionsBuilder registration site — these tests isolate the
/// https-scheme gate so a regression in either is caught independently.
/// </summary>
public sealed class AppSettingsSchemeValidatorTests
{
    private static IHostEnvironment HostEnvironment(string environmentName)
    {
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName = environmentName;
        return env;
    }

    // ── Production + http — fail ────────────────────────────────────────────

    [Fact]
    public void IsValidHttpsInProduction_WhenProductionAndHttp_ReturnsFalse()
    {
        // The headline regression case: operator configures AppSettings:BaseUrl = "http://…"
        // in Production. Without this gate, the app boots and emails one-time tokens over
        // plaintext HTTP. Validator MUST return false.
        var settings = new AppSettings { BaseUrl = "http://prod.example.com" };
        var env = HostEnvironment("Production");

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, env)
            .Should().BeFalse(
                "Production + http BaseUrl would email password-reset and " +
                "email-confirmation tokens over plaintext HTTP — the gate MUST refuse this");
    }

    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://example.com")]
    [InlineData("http://10.0.0.1")]
    [InlineData("http://prod.example.com:8080")]
    public void IsValidHttpsInProduction_WhenProductionAndHttpVariants_ReturnsFalse(string baseUrl)
    {
        // Variant sweep — every http:// form (loopback, hostname, IP, port) is rejected
        // equally. Catches a regression where a partial check (e.g. "starts with http://")
        // accepts a subset.
        var settings = new AppSettings { BaseUrl = baseUrl };
        var env = HostEnvironment("Production");

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, env).Should().BeFalse();
    }

    // ── Production + https — pass ───────────────────────────────────────────

    [Fact]
    public void IsValidHttpsInProduction_WhenProductionAndHttps_ReturnsTrue()
    {
        // The happy path: a properly configured Production deployment with an
        // https:// BaseUrl MUST pass.
        var settings = new AppSettings { BaseUrl = "https://prod.example.com" };
        var env = HostEnvironment("Production");

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, env).Should().BeTrue(
            "a valid https:// BaseUrl in Production is the entire point of this validator");
    }

    // ── Production + malformed URI — fail ───────────────────────────────────

    [Theory]
    [InlineData("not-a-uri")]
    [InlineData("://no-scheme")]
    [InlineData("")]
    public void IsValidHttpsInProduction_WhenProductionAndMalformed_ReturnsFalse(string baseUrl)
    {
        // Anything that fails Uri.TryCreate(UriKind.Absolute) MUST be rejected in
        // Production. Empty string is also caught here, but the pre-existing non-empty
        // validator already covers that case — this row exists to confirm a regression
        // in the scheme validator cannot accidentally start accepting garbage.
        var settings = new AppSettings { BaseUrl = baseUrl };
        var env = HostEnvironment("Production");

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, env).Should().BeFalse();
    }

    [Fact]
    public void IsValidHttpsInProduction_WhenProductionAndRelativeUri_ReturnsFalse()
    {
        // "prod.example.com" is not an absolute URI. The gate requires https://SCHEME
        // so a relative host would otherwise slip past Uri.TryCreate under a non-Absolute
        // kind. Production must require the operator to spell out the scheme.
        var settings = new AppSettings { BaseUrl = "prod.example.com" };
        var env = HostEnvironment("Production");

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, env).Should().BeFalse();
    }

    [Fact]
    public void IsValidHttpsInProduction_WhenProductionAndWhitespaceBaseUrl_ReturnsFalse()
    {
        // Defence-in-depth: whitespace BaseUrl. The pre-existing non-empty check
        // catches this first (IsNullOrWhiteSpace), but if that check is ever removed
        // or bypassed, the scheme gate MUST still reject — Uri.TryCreate on whitespace
        // returns false, so this falls through correctly.
        var settings = new AppSettings { BaseUrl = "   " };
        var env = HostEnvironment("Production");

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, env).Should().BeFalse();
    }

    // ── Non-Production — pass for any valid URI ─────────────────────────────

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Docker")]
    [InlineData("Testing")]
    public void IsValidHttpsInProduction_WhenNonProductionAndHttp_ReturnsTrue(string environmentName)
    {
        // Non-Production environments keep http working for local iteration. This
        // mirrors the ForwardedHeadersExtensions.DecideAction Layer 2 philosophy:
        // unconfigured is a WARN, not a FAIL-fast.
        var settings = new AppSettings { BaseUrl = "http://localhost" };

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, HostEnvironment(environmentName))
            .Should().BeTrue(
                $"non-Production environment '{environmentName}' MUST allow http:// " +
                "BaseUrl — the gate is Production-only");
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void IsValidHttpsInProduction_WhenNonProductionAndHttps_ReturnsTrue(string environmentName)
    {
        // Non-Production with https is also fine — the validator accepts any valid URI.
        var settings = new AppSettings { BaseUrl = "https://localhost" };

        AppSettingsSchemeValidator.IsValidHttpsInProduction(settings, HostEnvironment(environmentName))
            .Should().BeTrue();
    }
}