using Microsoft.Extensions.Options;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Identity;

/// <summary>
/// Closes the Production-only https-scheme gate for <c>AppSettings:BaseUrl</c>.
/// REQ-BURL-01 — the URL is embedded in password-reset and email-confirmation emails.
/// An http:// BaseUrl in Production would leak those one-time tokens over plaintext
/// HTTP. The validator MUST refuse to start in Production unless the scheme is
/// https:// (mirroring the ForwardedHeaders fail-closed contract: configured → OK;
/// missing + Production → fail-fast; missing + other env → no-op).
/// </summary>
[Collection("MiddlewareBehaviour.ProductionAppSettingsStartupFailure")]
public sealed class AppSettingsHttpsStartupValidationTests(
    ProductionAppSettingsHttpsStartupFailureFixture fixture)
{
    [Fact]
    public void ProductionWithHttpBaseUrl_BuildThrows()
    {
        // Sanity check — if StartupException is null the host built successfully,
        // which means the gate is NOT firing. The remaining tests would silently
        // pass against a null exception and give false confidence.
        fixture.StartupException.Should().NotBeNull(
            "Production + http BaseUrl MUST cause builder.Build() to throw — " +
            "if StartupException is null the gate is not firing and the app would " +
            "boot, then email one-time tokens over plaintext HTTP");
    }

    [Fact]
    public void ProductionWithHttpBaseUrl_ThrowsOptionsValidationException()
    {
        // The fail-fast MUST surface as OptionsValidationException — that is the
        // contract for OptionsBuilder.Validate + ValidateOnStart, and operators expect
        // it when reading the startup log.
        fixture.StartupException.Should().BeOfType<OptionsValidationException>(
            "ValidateOnStart failures surface as OptionsValidationException so " +
            "operators see a typed startup error");
    }

    [Fact]
    public void ProductionWithHttpBaseUrl_ExceptionMessageMentionsAppSettingsBaseUrl()
    {
        // The exception message MUST name the exact configuration key an operator
        // needs to set. Without that, an operator triaging the startup log would
        // have to read source code to know which JSON key to fix.
        fixture.StartupException.Should().NotBeNull();
        fixture.StartupException!.Message.Should().Contain("AppSettings:BaseUrl",
            "the actionable error MUST name AppSettings:BaseUrl so an operator " +
            "knows which JSON key to set");
    }

    [Fact]
    public void ProductionWithHttpBaseUrl_ExceptionMessageMentionsHttpsScheme()
    {
        // The exception message MUST also explain WHY the value is wrong — https
        // scheme is required because password-reset and email-confirmation tokens
        // cannot travel over plaintext HTTP. Without this hint, an operator could
        // "fix" the error by switching to a different non-https URL and still
        // silently leak tokens.
        fixture.StartupException.Should().NotBeNull();
        var message = fixture.StartupException!.Message;

        message.Should().Contain("https",
            "the actionable error MUST mention https so an operator understands " +
            "the fix is to switch to https:// and not just any valid URI");
    }

    [Fact]
    public void ProductionWithHttpBaseUrl_ExceptionMessageMentionsProduction()
    {
        // The exception MUST mention Production so an operator understands this is
        // an environment-specific fail-fast — Development/Staging/Docker/Testing
        // intentionally allow http:// for local iteration.
        fixture.StartupException.Should().NotBeNull();
        fixture.StartupException!.Message.Should().Contain("Production",
            "the actionable error MUST mention the Production environment so an " +
            "operator understands the fail-fast is environment-specific");
    }

    [Fact]
    public void ProductionWithHttpBaseUrl_ExceptionMessageMentionsEmailOrPasswordReset()
    {
        // The exception message MUST explain the impact (password-reset and
        // email-confirmation tokens over plaintext) so an operator understands the
        // severity and does not treat this as a routine config tweak.
        fixture.StartupException.Should().NotBeNull();
        var message = fixture.StartupException!.Message;

        (message.Contains("password", StringComparison.OrdinalIgnoreCase)
         || message.Contains("reset", StringComparison.OrdinalIgnoreCase)
         || message.Contains("email", StringComparison.OrdinalIgnoreCase)
         || message.Contains("confirmation", StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue(
                "the actionable error MUST reference the password-reset or " +
                "email-confirmation flow whose tokens are at risk, so an operator " +
                "treats the fix as security-critical and not as cosmetic");
    }
}