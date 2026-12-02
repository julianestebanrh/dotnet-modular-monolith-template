using HealthChecks.UI.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ModularMonolith.Api.Extensions;

/// <summary>
/// Production health checks for k8s-style readiness/liveness probes.
/// REQ-PH-01 (readiness dependency classification) and REQ-PH-02 (liveness isolation).
///
/// Design contract:
/// <list type="bullet">
///   <item><c>/health/ready</c> — runs every registered check tagged <c>"ready"</c>.
///         PostgreSQL default is <c>Unhealthy</c> (blocking — k8s pulls traffic).
///         Redis + Hangfire use <c>Degraded</c> (HTTP 200, pod stays in rotation).</item>
///   <item><c>/health/live</c> — runs only the <c>"self"</c> check. Never fails because
///         of external dependencies (REQ-PH-02).</item>
/// </list>
/// </summary>
internal static class HealthCheckExtensions
{
    public const string ReadyTag = "ready";
    public const string LiveTag = "live";

    // Checks that only ever degrade readiness must not outlast a platform readiness probe: a dependency that accepts
    // connections but never answers would otherwise make /health/ready wait out the client's own timeouts (15 s seen).
    // A timed-out check reports its failure status (Degraded), so readiness stays 200.
    private static readonly TimeSpan DegradedCheckTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Registers readiness/liveness health checks.
    ///
    /// MUST be called AFTER <c>builder.AddServiceDefaults()</c> — that registers the
    /// base <c>IHealthChecksBuilder</c> AND the <c>"self"</c> live-tagged check.
    ///
    /// Connection strings are read lazily (via <c>Func&lt;IServiceProvider, string&gt;</c>)
    /// so test fixtures that override <c>ConfigureAppConfiguration</c> after Program.cs
    /// registration still get picked up.
    /// </summary>
    public static IServiceCollection AddProductionHealthChecks(
        this IServiceCollection services)
    {
        var builder = services.AddHealthChecks();

        // Postgres — default failure status is Unhealthy (blocking). Required for k8s readiness.
        builder.AddNpgSql(
            connectionStringFactory: sp =>
                sp.GetRequiredService<IConfiguration>().GetConnectionString("appdb")
                    ?? throw new InvalidOperationException(
                        "ConnectionStrings:appdb is required for the Postgres readiness check."),
            name: "postgres",
            failureStatus: HealthStatus.Unhealthy,
            tags: [ReadyTag]);

        // Redis — Degraded (HTTP 200) when down. Cache outage must not block traffic.
        builder.AddRedis(
            connectionStringFactory: sp =>
                sp.GetRequiredService<IConfiguration>().GetConnectionString("redis")
                    ?? throw new InvalidOperationException(
                        "ConnectionStrings:redis is required for the Redis readiness check."),
            name: "redis",
            failureStatus: HealthStatus.Degraded,
            tags: [ReadyTag],
            timeout: DegradedCheckTimeout);

        // Hangfire — Degraded (HTTP 200) when down. Background job lag is not a
        // readiness gate; ops can alert separately.
        builder.AddHangfire(
            setup: _ => { },
            name: "hangfire",
            failureStatus: HealthStatus.Degraded,
            tags: [ReadyTag],
            timeout: DegradedCheckTimeout);

        return services;
    }

    /// <summary>
    /// Maps the production <c>/health/ready</c> and <c>/health/live</c> endpoints.
    ///
    /// Status code mapping:
    /// <list type="bullet">
    ///   <item>Healthy → 200</item>
    ///   <item>Degraded → 200 (REGR-PH-01: Redis/Hangfire outages stay non-blocking)</item>
    ///   <item>Unhealthy → 503 (REGR-PH-01: Postgres outage pulls traffic)</item>
    /// </list>
    /// </summary>
    public static IEndpointRouteBuilder MapProductionHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
            ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse,
        }).AllowAnonymous(); // Probes are unauthenticated; the fallback policy would otherwise deny them.

        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(LiveTag),
            ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse,
        }).AllowAnonymous();

        return endpoints;
    }
}