using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.AdminDeleteUser;

public sealed class AdminDeleteUserEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("identity/users/{userId:guid}", async (
            Guid userId,
            ICommandHandler<AdminDeleteUserCommand, Success> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new AdminDeleteUserCommand(userId), ct);

            return result.Match(
                _ => TypedResults.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Identity")
        .WithName("AdminDeleteUser")
        .WithSummary("Anonymize another user (admin only — users:manage permission).")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization("users:manage")
        .RequireRateLimiting("admin-policy");
    }
}