using System.Security.Claims;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Api.Middleware;

internal sealed record IdempotencyEntry(int StatusCode, string Body);

/// <summary>
/// Caches POST/PUT/PATCH responses keyed by Idempotency-Key header.
/// ICacheService is Singleton — resolved from root scope directly via constructor injection.
/// Only caches 2xx responses. Returns cached response immediately on replay.
/// </summary>
internal sealed class IdempotencyKeyMiddleware(
    RequestDelegate next,
    ICacheService cache)
{
    private const string IdempotencyHeader = "Idempotency-Key";
    private const string ReplayedHeader = "Idempotent-Replayed";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);

    public async Task InvokeAsync(HttpContext context)
    {
        // Only intercept mutating methods
        var method = context.Request.Method;
        if (!HttpMethods.IsPost(method) && !HttpMethods.IsPut(method) && !HttpMethods.IsPatch(method))
        {
            await next(context);
            return;
        }

        var keyHeader = context.Request.Headers[IdempotencyHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(keyHeader))
        {
            await next(context);
            return;
        }

        // Validate: must be a valid GUID
        if (!Guid.TryParse(keyHeader, out _))
        {
            context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            context.Response.ContentType = "application/problem+json";
            var problem = new
            {
                type = "https://tools.ietf.org/html/rfc9110#section-15.5.21",
                title = "Unprocessable Content",
                status = StatusCodes.Status422UnprocessableEntity,
                detail = "The Idempotency-Key header must be a valid GUID."
            };
            await context.Response.WriteAsJsonAsync(problem, context.RequestAborted);
            return;
        }

        // Scope by user + path: the same key from another user (or another endpoint)
        // must NEVER replay someone else's cached response
        var userId = context.User.FindFirstValue("sub")
                  ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? "anonymous";
        var cacheKey = $"idempotency:{userId}:{context.Request.Path}:{keyHeader}";

        // Return cached response if it exists
        var cached = await cache.GetAsync<IdempotencyEntry>(cacheKey, context.RequestAborted);
        if (cached is not null)
        {
            context.Response.StatusCode = cached.StatusCode;
            context.Response.ContentType = "application/json";
            context.Response.Headers[ReplayedHeader] = "true";
            await context.Response.WriteAsync(cached.Body, context.RequestAborted);
            return;
        }

        // Capture the response body so we can cache it
        var originalBody = context.Response.Body;
        using var captureStream = new MemoryStream();
        context.Response.Body = captureStream;

        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        var statusCode = context.Response.StatusCode;
        captureStream.Seek(0, SeekOrigin.Begin);
        var body = await new StreamReader(captureStream).ReadToEndAsync(context.RequestAborted);

        // Cache only 2xx responses
        if (statusCode is >= 200 and <= 299)
        {
            var entry = new IdempotencyEntry(statusCode, body);
            await cache.SetAsync(cacheKey, entry, CacheTtl, context.RequestAborted);
        }

        // Write captured body back to the original response stream
        if (!string.IsNullOrEmpty(body))
        {
            await originalBody.WriteAsync(
                System.Text.Encoding.UTF8.GetBytes(body),
                context.RequestAborted);
        }
    }
}
