using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Certificates.Features.GetCertificate;

public sealed class GetCertificateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("certificates/{id:guid}", async (
            Guid id,
            IQueryHandler<GetCertificateQuery, GetCertificateResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new GetCertificateQuery(id), ct);
            return result.Match(response => TypedResults.Ok(response), errors => errors.ToProblemDetails());
        })
        .WithTags("Certificates")
        .WithName("GetCertificate")
        .WithSummary("Get the authenticated owner's certificate status.")
        .Produces<GetCertificateResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
