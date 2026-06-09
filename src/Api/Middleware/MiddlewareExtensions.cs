namespace ModularMonolith.Api.Middleware;

internal static class MiddlewareExtensions
{
    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) =>
        app.UseMiddleware<CorrelationIdMiddleware>();

    public static IApplicationBuilder UseGlobalExceptionHandler(this IApplicationBuilder app) =>
        app.UseMiddleware<GlobalExceptionHandlerMiddleware>();

    public static IApplicationBuilder UseIdempotencyKey(this IApplicationBuilder app) =>
        app.UseMiddleware<IdempotencyKeyMiddleware>();
}
