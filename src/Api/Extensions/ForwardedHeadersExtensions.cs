using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Api.Extensions;

/// <summary>
/// Forwarded headers middleware for production behind a single trusted reverse proxy.
/// REQ-FH-01 (trusted single-hop forwarding) and REQ-FH-02 (single-hop limit, no multi-hop).
///
/// The middleware MUST be the FIRST middleware in the pipeline so that downstream
/// middleware (rate limiter, Serilog request logging) sees the real client IP via
/// <c>HttpContext.Connection.RemoteIpAddress</c> after the forwarded header has
/// rewritten it from the trusted proxy's IP.
/// </summary>
internal static class ForwardedHeadersExtensions
{
    private const string ConfigSection = "ForwardedHeaders";

    /// <summary>
    /// Builds a <see cref="ForwardedHeadersOptions"/> with:
    /// <list type="bullet">
    ///   <item>ForwardLimit = 1 (single trusted hop — multi-hop chains are NOT supported)</item>
    ///   <item>X-Forwarded-For + X-Forwarded-Proto</item>
    ///   <item>Default <c>KnownProxies</c>/<c>KnownIPNetworks</c> CLEARED, then re-populated
    ///         from the <c>ForwardedHeaders:KnownProxies</c> and <c>ForwardedHeaders:KnownNetworks</c>
    ///         configuration sections (IP addresses and CIDR strings respectively).</item>
    /// </list>
    /// </summary>
    public static ForwardedHeadersOptions BuildForwardedHeadersOptions(IConfiguration configuration)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };

        // Clear the framework defaults — the default KnownIPNetworks contains
        // 127.0.0.0/8 which would silently trust loopback-sourced forwarded headers.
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
    /// Adds the forwarded-headers middleware to the pipeline using
    /// <see cref="BuildForwardedHeadersOptions"/>. Intended to be the very first
    /// <c>Use*</c> call so all downstream middleware sees the real client IP.
    /// </summary>
    public static IApplicationBuilder UseProductionForwardedHeaders(
        this WebApplication app,
        IConfiguration configuration)
    {
        var options = BuildForwardedHeadersOptions(configuration);
        return app.UseForwardedHeaders(options);
    }
}