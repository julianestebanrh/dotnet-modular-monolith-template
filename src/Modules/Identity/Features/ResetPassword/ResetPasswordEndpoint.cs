using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.ResetPassword;

public sealed class ResetPasswordEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/auth/reset-password", async (
            ResetPasswordCommand command,
            ICommandHandler<ResetPasswordCommand, Success> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(command, ct);

            return result.Match(
                _ => TypedResults.Ok(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("ResetPassword")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireRateLimiting("auth-policy")
        .AllowAnonymous();
    }
}
