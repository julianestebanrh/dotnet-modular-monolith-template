using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

public sealed class LogoutEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/auth/logout", async (
            LogoutRequest request,
            ICommandHandler<LogoutCommand, Success> handler,
            CancellationToken ct) =>
        {
            var command = new LogoutCommand(request.RefreshToken);
            var result = await handler.Handle(command, ct);

            return result.Match(
                _ => TypedResults.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("Logout")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}

internal sealed record LogoutRequest(string RefreshToken);
