using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

public sealed class GetAllUsersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("admin/users",
            async (
                string? cursor,
                int pageSize,
                IQueryHandler<GetAllUsersQuery, PagedResult<UserDto>> handler,
                CancellationToken ct) =>
            {
                var query = new GetAllUsersQuery(cursor, pageSize == 0 ? 20 : pageSize);
                var result = await handler.Handle(query, ct);
                return result.Match(
                    paged => TypedResults.Ok(paged),
                    errors => errors.ToProblemDetails());
            })
.RequireAuthorization("users:manage")
        .WithTags("Admin")
        .WithName("GetAllUsers")
        .WithSummary("Get all users (admin, cursor-paginated)")
        .Produces<PagedResult<UserDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireRateLimiting("admin-policy");
    }
}
