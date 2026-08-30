using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ModularMonolith.Api.Extensions;

/// <summary>
/// Forwarded headers middleware for production behind a single trusted reverse proxy.
/// REQ-FH-01 (trusted single-hop forwarding) and REQ-FH-02 (single-hop limit, no multi-hop).
///
/// SECURITY CONTRACT — fail-closed when unconfigured:
///   <para>
///   ASP.NET Core's <c>ForwardedHeadersMiddleware.ApplyForwarders</c> only enforces a
///   source-IP allowlist when at least one of <c>KnownProxies</c>/<c>KnownIPNetworks</c>
///   is non-empty (<c>checkKnownIps = KnownIPNetworks.Count &gt; 0 || KnownProxies.Count &gt; 0</c>).
///   An EMPTY allowlist therefore means "trust every source", NOT "trust nothing".
///   That is the OPPOSITE of the safe default — an attacker can rotate the
///   <c>X-Forwarded-For</c> header to bypass any per-IP partitioning (rate limiter,
///   audit, lockout, etc.) that depends on <c>Connection.RemoteIpAddress</c>.
///   </para>
///   <para>
///   This extension implements fail-closed behaviour in three layers:
///   <list type="number">
///     <item><b>Layer 1 — fail closed.</b> When no trusted proxy/network is configured,
///           the middleware MUST NOT honour any <c>X-Forwarded-For</c>. It must never
///           silently trust everything.</item>
///     <item><b>Layer 2 — don't register the middleware when unconfigured.</b> If
///           neither <c>KnownProxies</c> nor <c>KnownNetworks</c> yields at least one
///           valid entry, do not add the forwarded-headers middleware to the pipeline
///           at all. With no middleware, nothing rewrites <c>Connection.RemoteIpAddress</c>.
///           Log a clear warning at startup.</item>
///     <item><b>Layer 3 — fail startup in Production.</b> If the environment is
///           Production and no trusted proxy/network is configured, the app must
///           FAIL TO START with an actionable exception naming the exact configuration
///           keys required. Non-Production environments (Development, Staging, Docker,
///           Testing) fall through to Layer 2 and simply run without the middleware.</item>
///   </list>
///   </para>
/// </summary>
internal static partial class ForwardedHeadersExtensions
{
    private const string ConfigSection = "ForwardedHeaders";
    private const string LoggerName = "ModularMonolith.Api.Extensions.ForwardedHeaders";

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Forwarded headers middleware NOT registered: no trusted proxy or network is configured via " +
                  "ForwardedHeaders:KnownProxies or ForwardedHeaders:KnownNetworks. " +
                  "X-Forwarded-For and X-Forwarded-Proto will be IGNORED on every request, and " +
                  "Connection.RemoteIpAddress will stay at the transport-level source. " +
                  "Set ForwardedHeaders:KnownProxies (e.g. \"10.0.0.1\") or " +
                  "ForwardedHeaders:KnownNetworks (e.g. \"10.0.0.0/8\") to enable forwarded-headers processing.")]
    private static partial void LogForwardedHeadersSkipped(ILogger logger);

    /// <summary>
    /// Decision returned by <see cref="DecideAction"/> — pure and unit-testable
    /// so the production / non-production branch can be exercised without spinning
    /// up an entire <c>WebApplication</c>.
    /// </summary>
    public enum ForwardedHeadersAction
    {
        /// <summary>Trusted proxy/network is configured — register the middleware.</summary>
        Register,

        /// <summary>Non-Production with no config — log a warning, skip the middleware.</summary>
        Skip,

        /// <summary>Production with no config — throw to refuse startup.</summary>
        FailFast,
    }

    /// <summary>
    /// Builds a <see cref="ForwardedHeadersOptions"/> with:
    /// <list type="bullet">
    ///   <item>ForwardLimit = 1 (single trusted hop — multi-hop chains are NOT supported)</item>
    ///   <item>X-Forwarded-For + X-Forwarded-Proto</item>
    ///   <item><c>KnownProxies</c>/<c>KnownIPNetworks</c> CLEARED (so the framework
    ///         default <c>127.0.0.1/8</c> cannot silently trust loopback-sourced
    ///         forwarded headers), then re-populated from the
    ///         <c>ForwardedHeaders:KnownProxies</c> and
    ///         <c>ForwardedHeaders:KnownNetworks</c> configuration sections (IP
    ///         addresses and CIDR strings respectively).</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// This method does NOT decide whether to register the middleware — see
    /// <see cref="DecideAction"/> and <see cref="UseProductionForwardedHeaders"/> for
    /// that. It only produces a configured <see cref="ForwardedHeadersOptions"/>
    /// instance when a trusted source is configured; with no config the returned
    /// options will have empty allowlists, which the caller MUST treat as
    /// "do not register" (an empty allowlist means "trust every source" in ASP.NET
    /// Core, NOT "trust nothing").
    /// </remarks>
    public static ForwardedHeadersOptions BuildForwardedHeadersOptions(IConfiguration configuration)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };

        // Clear the framework defaults — the default KnownIPNetworks contains
        // 127.0.0.0/8 which would silently trust loopback-sourced forwarded headers.
        // CRITICAL: an empty allowlist here means "trust every source" in
        // ForwardedHeadersMiddleware.ApplyForwarders, NOT "trust nothing". The
        // caller MUST treat empty allowlists as "do not register the middleware".
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        var section = configuration.GetSection(ConfigSection);

        foreach (var ip in section.GetSection("KnownProxies").Get<string[]>() ?? [])
        {
            if (IPAddress.TryParse(ip, out var parsed))
                options.KnownProxies.Add(parsed);
        }

        foreach (var cidr in section.GetSection("KnownNetworks").Get<string[]>() ?? [])
        {
            var slash = cidr.IndexOf('/');
            if (slash <= 0) continue;

            var ipPart = cidr[..slash];
            var prefixPart = cidr[(slash + 1)..];
            if (!IPAddress.TryParse(ipPart, out var networkIp)) continue;
            if (!int.TryParse(prefixPart, out var prefixLength)) continue;

            options.KnownIPNetworks.Add(new System.Net.IPNetwork(networkIp, prefixLength));
        }

        return options;
    }

    /// <summary>
    /// Pure decision function used by <see cref="UseProductionForwardedHeaders"/>:
    /// given the current configuration and environment name, returns whether the
    /// middleware should be registered, silently skipped (with a warning), or
    /// refused to start.
    /// </summary>
    /// <remarks>
    /// Exposed publicly so the Layer 3 fail-fast branch and the Layer 2
    /// skip-with-warning branch can be unit-tested without spinning up an
    /// entire <c>WebApplication</c>.
    /// </remarks>
    public static ForwardedHeadersAction DecideAction(
        IConfiguration configuration,
        string environmentName)
    {
        var options = BuildForwardedHeadersOptions(configuration);
        var hasTrustedSource = options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0;

        if (hasTrustedSource)
            return ForwardedHeadersAction.Register;

        return string.Equals(environmentName, Environments.Production, StringComparison.OrdinalIgnoreCase)
            ? ForwardedHeadersAction.FailFast
            : ForwardedHeadersAction.Skip;
    }

    /// <summary>
    /// Adds the forwarded-headers middleware to the pipeline, applying the
    /// three-layer fail-closed contract documented on the class. Designed to
    /// be the very first <c>Use*</c> call so all downstream middleware sees
    /// the real client IP when a trusted proxy is configured.
    /// </summary>
    public static IApplicationBuilder UseProductionForwardedHeaders(
        this WebApplication app,
        IConfiguration configuration)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerName);

        var action = DecideAction(configuration, app.Environment.EnvironmentName);

        switch (action)
        {
            case ForwardedHeadersAction.FailFast:
                throw new InvalidOperationException(
                    "Forwarded headers middleware cannot start in Production without a trusted proxy or " +
                    "network. An empty allowlist means \"trust every source\" in ASP.NET Core, not " +
                    "\"trust nothing\" — registering the middleware with no trusted source would let any " +
                    "client spoof X-Forwarded-For and silently bypass per-IP partitioning (rate limiter, " +
                    "audit, lockout). " +
                    "Configure at least one of: " +
                    "ForwardedHeaders:KnownProxies (e.g. \"10.0.0.1\") or " +
                    "ForwardedHeaders:KnownNetworks (e.g. \"10.0.0.0/8\"). " +
                    "Set them in appsettings.Production.json, or via environment variables " +
                    "ForwardedHeaders__KnownProxies__0 / ForwardedHeaders__KnownNetworks__0.");

            case ForwardedHeadersAction.Skip:
                LogForwardedHeadersSkipped(logger);
                return app;

            case ForwardedHeadersAction.Register:
            default:
                var options = BuildForwardedHeadersOptions(configuration);
                return app.UseForwardedHeaders(options);
        }
    }
}
