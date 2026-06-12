using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.ForgotPassword;

public sealed class ForgotPasswordEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/auth/forgot-password", async (
            ForgotPasswordCommand command,
            ICommandHandler<ForgotPasswordCommand, Success> handler,
            CancellationToken ct) =>
        {
            // ALWAYS return 204 — no body, no email enumeration signal
            await handler.Handle(command, ct);
            return TypedResults.NoContent();
        })
        .WithTags("Auth")
        .WithName("ForgotPassword")
        .Produces(StatusCodes.Status204NoContent)
        .RequireRateLimiting("auth-policy")
        .AllowAnonymous();
    }
}
