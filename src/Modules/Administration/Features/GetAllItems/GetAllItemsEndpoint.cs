#if (ExampleModule)
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllItems;

public sealed class GetAllItemsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("admin/items",
            async (
                string? cursor,
                int pageSize,
                IQueryHandler<GetAllItemsQuery, PagedResult<ItemAdminDto>> handler,
                CancellationToken ct) =>
            {
                var query = new GetAllItemsQuery(cursor, pageSize == 0 ? 20 : pageSize);
                var result = await handler.Handle(query, ct);
                return result.Match(
                    paged => TypedResults.Ok(paged),
                    errors => errors.ToProblemDetails());
            })
.RequireAuthorization("items:manage")
        .WithTags("Admin")
        .WithName("GetAllItems")
        .WithSummary("Get all items across all users (admin, cursor-paginated)")
        .Produces<PagedResult<ItemAdminDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireRateLimiting("admin-policy");
    }
}
#endif
