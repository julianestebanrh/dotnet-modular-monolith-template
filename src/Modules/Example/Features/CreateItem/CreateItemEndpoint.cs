using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Idempotency;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

public sealed class CreateItemEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("items", async (
            CreateItemCommand command,
            HttpContext context,
            ICommandHandler<CreateItemCommand, CreateItemResponse> handler,
            CancellationToken ct) =>
        {
            if (context.Request.Headers.TryGetValue(IdempotencyKey.HeaderName, out var values))
            {
                if (values.Count != 1 || !IdempotencyKey.TryNormalize(values[0], out var key))
                    return IdempotencyKey.InvalidKey();
                command = command with { IdempotencyKey = key };
            }
            var result = await handler.Handle(command, ct);

            return result.Match<IResult>(
                response => response.StoredResponse is { } stored
                    ? stored
                    : TypedResults.Created($"/api/v1/items/{response.ItemId}", response),
                errors => errors.ToProblemDetails());
        })
        .WithMetadata(new OwnerIdempotencyMetadata(CreateItemCommandHandler.Operation))
        .WithDescription("Optional Idempotency-Key: a GUID (maximum 128 characters). Same caller/key with different input returns 409; committed successes replay 201, JSON and Location. Without a key each request creates a new item.")
        .WithTags("Items")
        .WithName("CreateItem")
        .Produces<CreateItemResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
