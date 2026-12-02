using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ResendConfirmation;

public sealed class ResendConfirmationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("auth/resend-confirmation", async (
            ResendConfirmationCommand command,
            ICommandHandler<ResendConfirmationCommand, Success> handler,
            CancellationToken ct) =>
        {
            // Never expose account state or validation details in the response.
            await handler.Handle(command, ct);
            return TypedResults.NoContent();
        })
        .WithTags("Auth")
        .WithName("ResendConfirmation")
        .Produces(StatusCodes.Status204NoContent)
        .RequireRateLimiting("auth-policy")
        .AllowAnonymous();
    }
}
