using Asp.Versioning;
using Scalar.AspNetCore;

namespace ModularMonolith.Api.Extensions;

/// <summary>
/// OpenAPI + Scalar wiring, versioned per Asp.Versioning.OpenApi's supported pattern:
/// one OpenAPI document per API version, so adding a v2 endpoint (see CLAUDE.md §21)
/// automatically gets its own "/openapi/v2.json" document and its own Scalar entry —
/// no manual document wiring needed per new version.
/// </summary>
internal static class OpenApiExtensions
{
    /// <summary>
    /// Chains onto the <see cref="IApiVersioningBuilder"/> returned by
    /// <c>AddApiVersioning().AddApiExplorer(...)</c> — Asp.Versioning.OpenApi's
    /// <c>AddOpenApi</c> extension lives on that builder, not on <see cref="IServiceCollection"/>
    /// directly, so this must run as part of that same fluent chain in Program.cs.
    /// </summary>
    public static IApiVersioningBuilder AddOpenApiWithScalar(this IApiVersioningBuilder builder)
    {
        builder.AddOpenApi(options =>
        {
            options.Document.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
        });

        return builder;
    }

    /// <summary>
    /// Registers one Scalar document entry per discovered API version. The highest-numbered
    /// version (last in <c>DescribeApiVersions()</c>) is marked default so "/scalar/v1" still
    /// opens directly to the right document today, and to whichever version is newest once
    /// a v2 endpoint exists.
    /// </summary>
    public static WebApplication MapScalarApiReference(this WebApplication app)
    {
        app.MapScalarApiReference("/scalar/v1", options =>
        {
            options.Title = "ModularMonolith API";

            var descriptions = app.DescribeApiVersions();
            for (var i = 0; i < descriptions.Count; i++)
            {
                var description = descriptions[i];
                var isDefault = i == descriptions.Count - 1;
                options.AddDocument(description.GroupName, description.GroupName, isDefault: isDefault);
            }
        }).AllowAnonymous(); // Development-only tooling; exempt from the deny-by-default fallback policy.

        return app;
    }
}
