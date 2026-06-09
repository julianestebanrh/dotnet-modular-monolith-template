using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.Modules.Example.Features.GetItems;

public sealed class GetItemsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/v1/items", async (
            string? cursor,
            int pageSize,
            IQueryHandler<GetItemsQuery, PagedResult<ItemSummaryDto>> handler,
            CancellationToken ct) =>
        {
            var query = new GetItemsQuery(cursor, pageSize == 0 ? 20 : pageSize);
            var result = await handler.Handle(query, ct);

            return result.Match(
                paged => TypedResults.Ok(paged),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Items")
        .WithName("GetItems")
        .Produces<PagedResult<ItemSummaryDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
