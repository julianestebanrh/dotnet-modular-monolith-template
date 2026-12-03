using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Pdf;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class PdfServiceExtensions
{
    /// <summary>
    /// Optional Gotenberg rendering: absent Pdf:Gotenberg:BaseUrl registers nothing; otherwise options
    /// validate at startup. BaseUrl MUST be internal, never publicly exposed. Defaults: 30-second
    /// deadline (1–300), 25 MB request/PDF limits. No POST retries: the owning job controls retries.
    /// </summary>
    /// <param name="services">Services to register.</param>
    /// <param name="configuration">Configuration containing the optional Pdf:Gotenberg section.</param>
    /// <param name="configureHttpClients">
    /// Required host configuration, applied to both the renderer and GotenbergHealth clients.
    /// The host must remove the default resilience handler: ServiceDefaults adds a 10-second attempt
    /// timeout and retries to every client, which must neither cut short nor retry a render.
    /// The renderer enforces its own deadline across response headers and body streaming.
    /// </param>
    public static IServiceCollection AddPdfRendering(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<IHttpClientBuilder> configureHttpClients)
    {
        ArgumentNullException.ThrowIfNull(configureHttpClients);
        if (configuration["Pdf:Gotenberg:BaseUrl"] is null) return services;
        services.AddOptions<GotenbergOptions>().Bind(configuration.GetSection("Pdf:Gotenberg")).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<GotenbergOptions>, GotenbergOptionsValidator>());
        var renderer = services.AddHttpClient<IPdfRenderer, GotenbergPdfRenderer>((sp, client) =>
        {
            ConfigureAddress(sp, client);
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        configureHttpClients(renderer);
        var health = services.AddHttpClient("GotenbergHealth", (sp, client) =>
        {
            ConfigureAddress(sp, client);
            client.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<GotenbergOptions>>().Value.TimeoutSeconds);
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        configureHttpClients(health);
        services.AddHealthChecks().AddCheck<GotenbergHealthCheck>("gotenberg", failureStatus: HealthStatus.Degraded, tags: ["ready"]);
        return services;
    }

    private static void ConfigureAddress(IServiceProvider sp, HttpClient client)
    {
        var url = sp.GetRequiredService<IOptions<GotenbergOptions>>().Value.BaseUrl;
        client.BaseAddress = new Uri(url.TrimEnd('/') + "/");
    }
}
