using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.DeleteAccount;

public sealed class DeleteAccountEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("auth/me", async (
            ICommandHandler<DeleteAccountCommand, Success> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new DeleteAccountCommand(), ct);

            return result.Match(
                _ => TypedResults.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("DeleteAccount")
        .WithSummary("Anonymize the authenticated user's account (GDPR right-to-erasure).")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization();
    }
}