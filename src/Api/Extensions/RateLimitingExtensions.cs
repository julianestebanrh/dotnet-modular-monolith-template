using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ModularMonolith.Api.Middleware;

namespace ModularMonolith.Api.Extensions;

internal static class RateLimitingExtensions
{
    public static IServiceCollection AddRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddRateLimiter(options =>
        {
            options.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    ctx.HttpContext.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);

                await ctx.HttpContext.Response.WriteAsJsonAsync(
                    new ProblemDetails
                    {
                        Type = "https://tools.ietf.org/html/rfc6585#section-4",
                        Title = "Too many requests",
                        Status = StatusCodes.Status429TooManyRequests,
                        Detail = "Rate limit exceeded. Please try again later."
                    }, ct);
            };
        });

        // Read permit limits from IConfiguration so test fixtures can override them
        services.AddOptions<RateLimiterOptions>()
            .Configure<IConfiguration>((options, cfg) =>
            {
                var permitLimit = cfg.GetValue<int>("RateLimiting:PermitLimit", defaultValue: 100);
                var authPermitLimit = cfg.GetValue<int>("RateLimiting:AuthPermitLimit", defaultValue: 10);
                var windowSeconds = cfg.GetValue<int>("RateLimiting:WindowSeconds", defaultValue: 60);

                // Global limiter — applies to EVERY endpoint, partitioned per client IP
                // so one client can never exhaust the budget of the others
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ClientKey(httpContext),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = permitLimit,
                            Window = TimeSpan.FromSeconds(windowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0
                        }));

                // Stricter policy for auth routes (/api/v*/auth/*). The partition
                // key switches to the targeted account — extracted from the
                // request body by AuthAccountRateLimitKeyMiddleware — so a
                // distributed attacker can no longer rotate source IPs to
                // multiply the per-account budget. Falls back to client IP
                // for routes whose DTO has no `email` field (e.g. /auth/refresh).
                options.AddPolicy("auth-policy", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        AuthPolicyKey(httpContext),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = authPermitLimit,
                            Window = TimeSpan.FromSeconds(windowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0
                        }));
            });

        return services;
    }

    // Behind a reverse proxy, configure ForwardedHeaders so RemoteIpAddress is the real client IP
    private static string ClientKey(HttpContext httpContext) =>
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    /// <summary>
    /// Partition key for the <c>"auth-policy"</c> limiter. Prefers the email
    /// captured from the request body by <see cref="AuthAccountRateLimitKeyMiddleware"/>;
    /// falls back to <see cref="ClientKey"/> when the body did not carry an
    /// <c>email</c> field (RefreshTokenCommand, malformed JSON, etc.) — the
    /// previous behaviour for that case.
    /// </summary>
    private static string AuthPolicyKey(HttpContext httpContext)
    {
        if (httpContext.Items.TryGetValue(AuthAccountRateLimitKeyMiddleware.AccountKeyItem, out var value)
            && value is string accountKey
            && !string.IsNullOrEmpty(accountKey))
        {
            // Prefix so an email can never collide with an IP-shaped IP
            // string and so logs make the partition obvious at a glance.
            return $"account:{accountKey}";
        }

        return $"ip:{ClientKey(httpContext)}";
    }
}
