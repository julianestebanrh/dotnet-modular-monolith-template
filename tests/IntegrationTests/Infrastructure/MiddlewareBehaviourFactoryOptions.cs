namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// Knobs that drive <see cref="MiddlewareBehaviourFactory"/>.
/// Each test collection has its own factory instance with its own option set,
/// so a Production-environment fixture cannot leak its environment into a
/// Development-environment test.
/// </summary>
public sealed record MiddlewareBehaviourFactoryOptions
{
    /// <summary>
    /// ASP.NET Core environment name passed to <c>IWebHostBuilder.UseEnvironment</c>.
    /// <c>null</c> leaves the host environment at the framework default
    /// (whatever Aspire / WebApplicationFactory chose).
    /// </summary>
    public string? Environment { get; init; }

    /// <summary>
    /// IPv4 or IPv6 address that the forwarded-headers middleware should treat
    /// as a trusted proxy. <c>null</c> means no trusted proxies — every
    /// <c>X-Forwarded-For</c> is then ignored.
    /// </summary>
    public string? TrustedProxy { get; init; }

    /// <summary>
    /// IP address the test probe middleware stamps onto
    /// <c>HttpContext.Connection.RemoteIpAddress</c> when it is null (TestServer
    /// default). Must be a value that lets the surrounding forwarded-headers
    /// scenario work — i.e. an IP that is, or is not, in <see cref="TrustedProxy"/>
    /// depending on what the test is trying to observe.
    /// </summary>
    public string? ProbeRemoteIp { get; init; }

    /// <summary>
    /// Global rate-limit permit budget per client IP. Default is high enough
    /// that no ordinary test request is throttled; rate-limiter partitioning
    /// tests pass a small number (3-5) so they can exhaust the budget fast.
    /// </summary>
    public int PermitLimit { get; init; } = 10_000;

    /// <summary>
    /// Permit budget for the <c>"auth-policy"</c> named limiter, applied to
    /// <c>/api/v1/auth/*</c> endpoints. Default is high enough that no ordinary
    /// test request is throttled; auth-policy partitioning tests pass a small
    /// number (3-5) so they can exhaust the budget fast without triggering the
    /// global limiter.
    /// </summary>
    public int AuthPermitLimit { get; init; } = 10_000;
}

