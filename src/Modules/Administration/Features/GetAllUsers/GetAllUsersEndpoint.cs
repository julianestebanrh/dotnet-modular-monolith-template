using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

public sealed class GetAllUsersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/v1/admin/users",
            async (
                IQueryHandler<GetAllUsersQuery, IReadOnlyList<UserDto>> handler,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(new GetAllUsersQuery(), ct);
                return result.Match(
                    users => TypedResults.Ok(users),
                    errors => errors.ToProblemDetails());
            })
            .RequireAuthorization("users:manage")
            .WithTags("Admin")
            .WithName("GetAllUsers")
            .WithSummary("Get all users (admin)")
            .Produces<IReadOnlyList<UserDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
