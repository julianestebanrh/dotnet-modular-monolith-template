using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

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

                // Default policy — applied to all endpoints unless a more specific policy is used
                options.AddFixedWindowLimiter("default-policy", opt =>
                {
                    opt.PermitLimit = permitLimit;
                    opt.Window = TimeSpan.FromSeconds(windowSeconds);
                    opt.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
                    opt.QueueLimit = 0;
                });

                // Stricter policy for auth routes (/api/v1/auth/*)
                options.AddFixedWindowLimiter("auth-policy", opt =>
                {
                    opt.PermitLimit = authPermitLimit;
                    opt.Window = TimeSpan.FromSeconds(windowSeconds);
                    opt.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
                    opt.QueueLimit = 0;
                });
            });

        return services;
    }
}
