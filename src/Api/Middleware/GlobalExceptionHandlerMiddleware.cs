using Microsoft.AspNetCore.Mvc;
using ModularMonolith.Shared.Application.Exceptions;

namespace ModularMonolith.Api.Middleware;

internal sealed partial class GlobalExceptionHandlerMiddleware(
    RequestDelegate next,
    ILogger<GlobalExceptionHandlerMiddleware> logger)
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception. CorrelationId: {CorrelationId}")]
    private partial void LogUnhandledException(Exception ex, string correlationId);

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (TokenRevocationUnavailableException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "1";
            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.6.4",
                Title = "Authentication service temporarily unavailable",
                Status = StatusCodes.Status503ServiceUnavailable,
                Detail = "Token revocation is temporarily unavailable. Please retry later."
            }, options: (System.Text.Json.JsonSerializerOptions?)null,
                contentType: "application/problem+json", cancellationToken: context.RequestAborted);
        }
        catch (Exception ex)
        {
            var correlationId = context.Items["CorrelationId"] as string ?? "unknown";
            LogUnhandledException(ex, correlationId);

            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/problem+json";

            var problem = new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
                Title = "An unexpected error occurred",
                Status = StatusCodes.Status500InternalServerError,
                Detail = "An internal server error has occurred. Please try again later.",
                Extensions = { ["correlationId"] = correlationId }
            };

            await context.Response.WriteAsJsonAsync(problem, context.RequestAborted);
        }
    }
}
