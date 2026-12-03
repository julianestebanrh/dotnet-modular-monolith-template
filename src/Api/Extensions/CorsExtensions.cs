namespace ModularMonolith.Api.Extensions;

internal static class CorsExtensions
{
    internal const string PolicyName = "AllowedOrigins";

    /// <summary>
    /// Configures CORS from "Cors:AllowedOrigins" in configuration.
    /// Empty array = block all origins (fail-secure default for production).
    /// Development appsettings should list localhost origins.
    /// </summary>
    public static IServiceCollection AddCorsWithPolicy(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

        services.AddCors(options =>
        {
            options.AddPolicy(PolicyName, policy =>
            {
                if (origins.Length > 0)
                    policy.WithOrigins(origins)
                          .AllowAnyMethod()
                          .AllowAnyHeader()
                          .AllowCredentials();
                else
                    // No origins configured — block all cross-origin requests (fail-secure)
                    policy.SetIsOriginAllowed(_ => false);
            });
        });

        return services;
    }
}
