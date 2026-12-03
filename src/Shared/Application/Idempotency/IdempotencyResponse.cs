using Microsoft.AspNetCore.Http;

namespace ModularMonolith.Shared.Application.Idempotency;

/// <summary>
/// An operation's explicitly approved, non-sensitive response representation.
/// Do not use for credentials, cookies or token responses. Dynamic security/transport headers are not replayed.
/// </summary>
public sealed record IdempotencyResponse(
    int StatusCode, string Body, string ContentType, string? Location = null, bool Replayed = false) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCode;
        httpContext.Response.ContentType = ContentType;
        if (Location is not null) httpContext.Response.Headers.Location = Location;
        if (Replayed) httpContext.Response.Headers["Idempotent-Replayed"] = "true";
        await httpContext.Response.WriteAsync(Body, httpContext.RequestAborted);
    }
}
