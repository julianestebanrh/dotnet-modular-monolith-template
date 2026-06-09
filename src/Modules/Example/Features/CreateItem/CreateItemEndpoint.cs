using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

public sealed class CreateItemEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/items", async (
            CreateItemCommand command,
            ICommandHandler<CreateItemCommand, CreateItemResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(command, ct);

            return result.Match(
                response => TypedResults.Created($"/api/v1/items/{response.ItemId}", response),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Items")
        .WithName("CreateItem")
        .Produces<CreateItemResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
