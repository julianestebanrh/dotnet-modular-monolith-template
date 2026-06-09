using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace ModularMonolith.Api.Extensions;

internal sealed class BearerSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();

        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Enter your JWT access token."
        };

        // Global security requirement — Bearer applies to all operations by default.
        // Open endpoints (login, register) succeed without a token; the lock icon in Scalar
        // is cosmetic for those routes but enables the auth flow for protected endpoints.
        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("Bearer", document, "")] = []
        });

        return Task.CompletedTask;
    }
}
