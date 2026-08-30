using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Closes Layer 3 of the fail-closed forwarded-headers contract: the app MUST
/// refuse to start in Production without a configured trusted proxy/network,
/// and the exception MUST name the exact configuration keys an operator needs
/// to set.
///
/// An empty allowlist means "trust every source" in ASP.NET Core, NOT "trust
/// nothing" — silently continuing to start would let any client spoof
/// <c>X-Forwarded-For</c> and trivially bypass the rate limiter, audit log,
/// and lockout policy (all of which partition on
/// <c>Connection.RemoteIpAddress</c>). The fail-fast is the only way to make
/// sure a Production deploy never accidentally ships with the unsafe default.
/// </summary>
[Collection("MiddlewareBehaviour.ProductionStartupFailure")]
public sealed class ForwardedHeadersStartupValidationTests(ProductionStartupFailureFixture fixture)
{
    [Fact]
    public void ProductionWithoutTrustedProxy_BuildThrows()
    {
        // Sanity check — the test fixture's purpose is to capture the
        // builder.Build() throw. If this assertion fails, the fixture
        // failed to wire up (e.g. container never started) and the test
        // below would silently pass against a null StartupException.
        fixture.StartupException.Should().NotBeNull(
            "Production + no trusted proxy MUST cause builder.Build() to throw; " +
            "if StartupException is null the host built successfully, which means " +
            "Layer 3 of the fail-closed contract is not firing");
    }

    [Fact]
    public void ProductionWithoutTrustedProxy_ThrowsInvalidOperationException()
    {
        fixture.StartupException.Should().BeOfType<InvalidOperationException>(
            "the fail-fast MUST be an InvalidOperationException so operators see " +
            "a startup error rather than a generic crash");
    }

    [Fact]
    public void ProductionWithoutTrustedProxy_ExceptionMessageMentionsForwardedHeadersKnownProxies()
    {
        // The exception message MUST name the exact configuration key. An operator
        // who reads the startup log needs to know which JSON key to set without
        // having to read the source code.
        fixture.StartupException.Should().NotBeNull();
        var message = fixture.StartupException!.Message;

        message.Should().Contain("ForwardedHeaders:KnownProxies",
            "the actionable error MUST name ForwardedHeaders:KnownProxies so an operator " +
            "knows which JSON key to set");
        message.Should().Contain("ForwardedHeaders:KnownNetworks",
            "the actionable error MUST name ForwardedHeaders:KnownNetworks so an operator " +
            "knows the CIDR alternative is also accepted");
    }

    [Fact]
    public void ProductionWithoutTrustedProxy_ExceptionMessageMentionsProduction()
    {
        // The exception message MUST mention the Production environment, so an
        // operator triaging the startup error understands it is environment-specific
        // (Development / Staging / Docker intentionally fall through to Layer 2).
        fixture.StartupException.Should().NotBeNull();
        fixture.StartupException!.Message.Should().Contain("Production",
            "the actionable error MUST mention the Production environment so an operator " +
            "understands the fail-fast is environment-specific");
    }

    [Fact]
    public void ProductionWithoutTrustedProxy_ExceptionMessageMentionsEnvVarOverride()
    {
        // The exception message MUST also name the environment-variable override
        // path (ForwardedHeaders__KnownProxies__0), because most Production
        // deployments inject config via env vars rather than files.
        fixture.StartupException.Should().NotBeNull();
        fixture.StartupException!.Message.Should().Contain("ForwardedHeaders__KnownProxies",
            "the actionable error MUST name the ForwardedHeaders__KnownProxies env-var " +
            "override because most Production deployments inject config via env vars");
    }
}
