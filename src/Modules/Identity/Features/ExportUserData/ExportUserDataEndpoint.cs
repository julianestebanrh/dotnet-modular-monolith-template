using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.ExportUserData;

public sealed class ExportUserDataEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("auth/me/export", async (
            IQueryHandler<ExportUserDataQuery, ExportUserDataResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new ExportUserDataQuery(), ct);

            return result.Match(
                response => TypedResults.Ok(response),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("ExportUserData")
        .WithSummary("Export the authenticated user's portable account data (GDPR data portability).")
        .Produces<ExportUserDataResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization()
        .RequireRateLimiting("export-policy");
    }
}