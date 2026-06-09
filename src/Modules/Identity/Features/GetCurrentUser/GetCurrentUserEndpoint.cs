using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.GetCurrentUser;

public sealed class GetCurrentUserEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/v1/auth/me", async (
            IQueryHandler<GetCurrentUserQuery, GetCurrentUserResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new GetCurrentUserQuery(), ct);

            return result.Match(
                response => TypedResults.Ok(response),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("GetCurrentUser")
        .Produces<GetCurrentUserResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
