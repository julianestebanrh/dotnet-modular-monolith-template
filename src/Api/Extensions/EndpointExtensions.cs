using System.Reflection;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Api.Extensions;

internal static class EndpointExtensions
{
    /// <summary>
    /// Scans the provided assemblies for IEndpoint implementations and registers them with DI.
    /// Modules already call AddEndpoints(Assembly) themselves — this method is for any
    /// Api-host-level endpoints (e.g. custom health, diagnostics).
    /// </summary>
    public static IServiceCollection AddEndpointsFromAssemblies(
        this IServiceCollection services,
        params Assembly[] assemblies)
    {
        foreach (var assembly in assemblies)
            services.AddEndpoints(assembly);

        return services;
    }

    /// <summary>
    /// Maps all IEndpoint implementations registered in the DI container.
    /// </summary>
    public static IEndpointRouteBuilder MapEndpoints(this IEndpointRouteBuilder app)
    {
        var endpoints = app.ServiceProvider.GetRequiredService<IEnumerable<IEndpoint>>();
        foreach (var endpoint in endpoints)
            endpoint.MapEndpoint(app);

        return app;
    }
}
