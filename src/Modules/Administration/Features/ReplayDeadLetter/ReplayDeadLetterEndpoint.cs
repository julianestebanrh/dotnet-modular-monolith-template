using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Administration.Features.ReplayDeadLetter;

public sealed class ReplayDeadLetterEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("admin/outbox/dead-letters/{messageId:guid}/replay",
            async (
                Guid messageId,
                ICommandHandler<ReplayDeadLetterCommand, Success> handler,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(new ReplayDeadLetterCommand(messageId), ct);
                return result.Match(
                    _ => TypedResults.Accepted((string?)null),
                    errors => errors.ToProblemDetails());
            })
        .RequireAuthorization(Permissions.Outbox.Manage)
        .WithTags("Admin")
        .WithName("ReplayOutboxDeadLetter")
        .WithSummary("Queue a dead-lettered Outbox message for delivery again (admin, outbox:manage)")
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireRateLimiting("admin-policy");
    }
}
