using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.Register;

public sealed class RegisterEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/auth/register", async (
            RegisterCommand command,
            ICommandHandler<RegisterCommand, RegisterResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(command, ct);

            return result.Match(
                response => TypedResults.Created($"/api/v1/users/{response.UserId}", response),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("Register")
        .Produces<RegisterResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireRateLimiting("auth-policy")
        .AllowAnonymous();
    }
}
