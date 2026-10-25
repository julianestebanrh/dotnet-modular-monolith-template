using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Certificates.Features.CreateCertificate;

public sealed class CreateCertificateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("certificates", async (
            CreateCertificateCommand command,
            ICommandHandler<CreateCertificateCommand, CreateCertificateResponse> handler,
            CancellationToken ct) =>
        {
            var result = await handler.Handle(command, ct);
            return result.Match(
                response => TypedResults.Created($"/api/v1/certificates/{response.CertificateId}", response),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Certificates")
        .WithName("CreateCertificate")
        .WithSummary("Request a certificate and asynchronous PDF generation.")
        .Produces<CreateCertificateResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}
