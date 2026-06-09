using Scalar.AspNetCore;

namespace ModularMonolith.Api.Extensions;

internal static class OpenApiExtensions
{
    public static IServiceCollection AddOpenApiWithScalar(this IServiceCollection services)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
        });

        return services;
    }

    public static WebApplication MapScalarApiReference(this WebApplication app)
    {
        app.MapScalarApiReference("/scalar/v1", options =>
        {
            options.Title = "ModularMonolith API";
            options.WithOpenApiRoutePattern("/openapi/v1.json");
        });

        return app;
    }
}
