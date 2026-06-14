using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.ConfirmEmail;

public sealed class ConfirmEmailEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        // GET with query string: /api/v{version}/auth/confirm-email?email=...&token=...
        app.MapGet("auth/confirm-email", async (
            string email,
            string token,
            ICommandHandler<ConfirmEmailCommand, Success> handler,
            CancellationToken ct) =>
        {
            var command = new ConfirmEmailCommand(email, token);
            var result = await handler.Handle(command, ct);

            return result.Match(
                _ => TypedResults.Ok(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("ConfirmEmail")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .AllowAnonymous();
    }
}
