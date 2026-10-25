using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Certificates.Features.DownloadCertificate;

public sealed class DownloadCertificateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("certificates/{id:guid}/download", async (
            Guid id,
            IQueryHandler<DownloadCertificateQuery, Stream> handler,
            HttpResponse response,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(new DownloadCertificateQuery(id), ct);
            if (result.IsError) return result.Errors.ToProblemDetails();

            response.Headers.ContentDisposition = "attachment; filename=\"certificate.pdf\"";
            // The framework's stream result disposes the stream after execution, including on abort.
            return (IResult)TypedResults.Stream(result.Value, "application/pdf");
        })
        .WithTags("Certificates")
        .WithName("DownloadCertificate")
        .WithSummary("Download the authenticated owner's ready certificate as a PDF attachment.")
        .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .RequireAuthorization();
    }
}
