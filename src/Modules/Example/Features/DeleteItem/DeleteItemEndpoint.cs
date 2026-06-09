using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Example.Features.DeleteItem;

public sealed class DeleteItemEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/v1/items/{itemId:guid}", async (
            Guid itemId,
            ICommandHandler<DeleteItemCommand, Success> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new DeleteItemCommand(itemId), ct);

            return result.Match(
                _ => TypedResults.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Items")
        .WithName("DeleteItem")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
