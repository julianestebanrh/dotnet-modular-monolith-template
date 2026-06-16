using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

public sealed class PublishItemEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("items/{id:guid}/publish", async (
            Guid id,
            ICommandHandler<PublishItemCommand, Success> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new PublishItemCommand(id), ct);

            return result.Match(
                _ => Results.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Items")
        .WithName("PublishItem")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization();
    }
}
