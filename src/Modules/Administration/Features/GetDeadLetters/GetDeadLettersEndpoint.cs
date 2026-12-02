using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetDeadLetters;

public sealed class GetDeadLettersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("admin/outbox/dead-letters",
            async (
                int? take,
                IQueryHandler<GetDeadLettersQuery, IReadOnlyList<DeadLetterMessageDto>> handler,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(new GetDeadLettersQuery(take ?? 50), ct);
                return result.Match(
                    messages => TypedResults.Ok(messages),
                    errors => errors.ToProblemDetails());
            })
        .RequireAuthorization(Permissions.Outbox.Manage)
        .WithTags("Admin")
        .WithName("GetOutboxDeadLetters")
        .WithSummary("List dead-lettered Outbox messages across modules, newest first (admin, outbox:manage)")
        .Produces<IReadOnlyList<DeadLetterMessageDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireRateLimiting("admin-policy");
    }
}
