using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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
                var adminPermitLimit = cfg.GetValue<int>("RateLimiting:AdminPermitLimit", defaultValue: 30);
                var exportPermitLimit = cfg.GetValue<int>("RateLimiting:ExportPermitLimit", defaultValue: 5);
                var windowSeconds = cfg.GetValue<int>("RateLimiting:WindowSeconds", defaultValue: 60);
                var exportWindowSeconds = cfg.GetValue<int>("RateLimiting:ExportWindowSeconds", defaultValue: 3600);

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

                // Per-user policy for admin bulk/destructive endpoints
                // (GET admin/users, GET admin/items, DELETE identity/users/{id}).
                // These endpoints already require authorization so HttpContext.User
                // is populated by the time the partition function runs — see
                // Program.cs where UseAuthentication + UseAuthorization come
                // before UseRateLimiter. Partitioning on the `sub` claim gives
                // each admin their own budget even when they share an IP with
                // other admins behind the same NAT/proxy, complementing the
                // Generic GlobalLimiter without replacing it. The framework's
                // CombinedAcquire applies GlobalLimiter AND the named policy
                // with AND semantics, so both still gate every request.
                options.AddPolicy("admin-policy", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        UserOrIpKey(httpContext),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = adminPermitLimit,
                            Window = TimeSpan.FromSeconds(windowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0
                        }));

                // Per-user policy for the GDPR data-portability export
                // (GET auth/me/export). A real-world abuse target, so the
                // budget is intentionally tight (5 per hour per user, not
                // per minute) on its OWN window — GDPR exports aggregate
                // every related row of the account, so allowing dozens per
                // minute gives a compromised token too much free rein even
                // when the admin/auth limits are intact.
                options.AddPolicy("export-policy", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        UserOrIpKey(httpContext),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = exportPermitLimit,
                            Window = TimeSpan.FromSeconds(exportWindowSeconds),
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

    /// <summary>
    /// Partition key for the user-scoped policies (<c>"admin-policy"</c> and
    /// <c>"export-policy"</c>). Prefers the authenticated <c>sub</c> claim
    /// (as emitted by <c>JwtService</c>) — falls back to <see cref="ClaimTypes.NameIdentifier"/>
    /// for the same claim under its type-mapped identity, mirroring the
    /// <c>CurrentUserService</c> resolution pattern.
    ///
    /// Falls back to <see cref="ClientKey"/> when no sub is present. Every
    /// endpoint tagged with these policies is <c>.RequireAuthorization(...)</c>
    /// so unauthenticated requests would normally be rejected by the
    /// authorization middleware before reaching the rate limiter — the
    /// IP fallback is purely defensive so the partition function can never
    /// throw inside the rate-limiter pipeline (which has no recovery path).
    /// </summary>
    private static string UserOrIpKey(HttpContext httpContext)
    {
        var userId = httpContext.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                     ?? httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);

        return string.IsNullOrEmpty(userId) ? $"ip:{ClientKey(httpContext)}" : $"user:{userId}";
    }
}
