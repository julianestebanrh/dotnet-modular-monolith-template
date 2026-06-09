#if (ExampleModule)
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllItems;

public sealed class GetAllItemsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/v1/admin/items",
            async (
                IQueryHandler<GetAllItemsQuery, IReadOnlyList<ItemAdminDto>> handler,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(new GetAllItemsQuery(), ct);
                return result.Match(
                    items => TypedResults.Ok(items),
                    errors => errors.ToProblemDetails());
            })
            .RequireAuthorization("items:manage")
            .WithTags("Admin")
            .WithName("GetAllItems")
            .WithSummary("Get all items across all users (admin)")
            .Produces<IReadOnlyList<ItemAdminDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
#endif
