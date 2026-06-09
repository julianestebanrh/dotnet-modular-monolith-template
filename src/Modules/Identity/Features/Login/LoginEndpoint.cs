using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.Login;

public sealed class LoginEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/auth/login", async (
            LoginCommand command,
            ICommandHandler<LoginCommand, LoginResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(command, ct);

            return result.Match(
                response => TypedResults.Ok(response),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("Login")
        .Produces<LoginResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireRateLimiting("auth-policy")
        .AllowAnonymous();
    }
}
