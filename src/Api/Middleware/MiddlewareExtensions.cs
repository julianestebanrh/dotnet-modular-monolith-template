namespace ModularMonolith.Api.Middleware;

internal static class MiddlewareExtensions
{
    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) =>
        app.UseMiddleware<CorrelationIdMiddleware>();

    public static IApplicationBuilder UseGlobalExceptionHandler(this IApplicationBuilder app) =>
        app.UseMiddleware<GlobalExceptionHandlerMiddleware>();

    public static IApplicationBuilder UseIdempotencyKey(this IApplicationBuilder app) =>
        app.UseMiddleware<IdempotencyKeyMiddleware>();

    /// <summary>
    /// Attaches a per-account partition key to <c>HttpContext.Items</c> BEFORE
    /// <c>UseRateLimiter</c> runs. Must be registered immediately above
    /// <c>UseRateLimiter</c> in <c>Program.cs</c> — the rate-limiter policy
    /// reads the key synchronously and cannot read the request body itself.
    /// </summary>
    public static IApplicationBuilder UseAuthAccountRateLimitKey(this IApplicationBuilder app) =>
        app.UseMiddleware<AuthAccountRateLimitKeyMiddleware>();
}
