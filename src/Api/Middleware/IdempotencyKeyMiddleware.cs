using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ModularMonolith.Shared.Application.Idempotency;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Api.Middleware;

internal sealed record IdempotencyEntry(int StatusCode, byte[] Body, string? ContentType, string? Location);

/// <summary>
/// Legacy best-effort 30-minute response replay, NOT transactional write idempotency.
/// Concurrent misses and cache loss can execute a write again. Owner-opted endpoints always bypass it.
/// </summary>
internal sealed class IdempotencyKeyMiddleware(RequestDelegate next,
    [FromKeyedServices(CacheServiceKeys.BestEffort)] ICacheService cache)
{
    private const int MaxRequestBytes = 64 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);

    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (context.GetEndpoint()?.Metadata.GetMetadata<OwnerIdempotencyMetadata>() is not null ||
            (!HttpMethods.IsPost(method) && !HttpMethods.IsPut(method) && !HttpMethods.IsPatch(method)) ||
            !context.Request.Headers.TryGetValue(IdempotencyKey.HeaderName, out var values))
        {
            await next(context);
            return;
        }

        // Never replay authentication tokens or collapse unauthenticated callers into one cache identity.
        // Authorization runs before this middleware in Program; opted-in owners validate their own header.
        var userId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (context.User.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(userId) ||
            context.Request.Path.Value?.Contains("/auth/", StringComparison.OrdinalIgnoreCase) == true)
        {
            await next(context);
            return;
        }
        if (values.Count != 1 || !IdempotencyKey.TryNormalize(values[0], out var key))
        {
            await IdempotencyKey.InvalidKey().ExecuteAsync(context);
            return;
        }

        var bodyHash = await RequestHashAsync(context);
        if (bodyHash is null)
        {
            await next(context);
            return;
        }
        // Version the namespace: old user/path-only cache records must never be read by the safer scope.
        var scope = JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            userId, method, context.Request.PathBase.Value, context.Request.Path.Value,
            context.Request.QueryString.Value, context.Request.ContentType, key, bodyHash
        });
        var cacheKey = $"idempotency:legacy:v2:{Convert.ToHexString(SHA256.HashData(scope))}";
        var cached = await cache.GetAsync<IdempotencyEntry>(cacheKey, context.RequestAborted);
        if (cached is not null)
        {
            context.Response.StatusCode = cached.StatusCode;
            context.Response.ContentType = cached.ContentType;
            if (cached.Location is not null) context.Response.Headers.Location = cached.Location;
            context.Response.Headers["Idempotent-Replayed"] = "true";
            await context.Response.Body.WriteAsync(cached.Body, context.RequestAborted);
            return;
        }

        var originalBody = context.Response.Body;
        using var capture = new MemoryStream();
        context.Response.Body = capture;
        try { await next(context); }
        finally { context.Response.Body = originalBody; }

        if (context.Response.StatusCode is >= 200 and <= 299 &&
            !context.Response.Headers.ContainsKey("Set-Cookie") &&
            !context.Response.Headers.CacheControl.ToString().Contains("no-store", StringComparison.OrdinalIgnoreCase))
        {
            await cache.SetAsync(cacheKey, new IdempotencyEntry(context.Response.StatusCode, capture.ToArray(),
                context.Response.ContentType, context.Response.Headers.Location.FirstOrDefault()), CacheTtl, context.RequestAborted);
        }
        capture.Position = 0;
        await capture.CopyToAsync(originalBody, context.RequestAborted);
    }

    private static async Task<string?> RequestHashAsync(HttpContext context)
    {
        // Do not wrap unknown-length streams: downstream reads could otherwise spill to disk.
        if (context.Request.ContentLength is null or > MaxRequestBytes) return null;
        // Hash only a known, bounded HTTP body and leave it available to the endpoint.
        context.Request.EnableBuffering(bufferThreshold: MaxRequestBytes + 1);
        var body = new byte[MaxRequestBytes + 1];
        var count = 0;
        try
        {
            while (count < body.Length)
            {
                var read = await context.Request.Body.ReadAsync(body.AsMemory(count), context.RequestAborted);
                if (read == 0) break;
                count += read;
            }
            return count > MaxRequestBytes ? null : Convert.ToHexString(SHA256.HashData(body.AsSpan(0, count)));
        }
        finally { context.Request.Body.Position = 0; }
    }
}
