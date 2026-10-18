using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Templating;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class TemplateServiceExtensions
{
    /// <summary>
    /// Adds the standalone singleton renderer. Limits can be configured with TemplateRendererOptions.
    /// </summary>
    public static IServiceCollection AddTemplateRendering(this IServiceCollection services)
    {
        services.AddOptions<TemplateRendererOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TemplateRendererOptions>, TemplateRendererOptionsValidator>());
        services.TryAddSingleton<ITemplateRenderer, FluidTemplateRenderer>();
        return services;
    }

    /// <summary>
    /// Allows access to this model's public properties; nested model types require their own registration.
    /// May be called before or after AddTemplateRendering, before building the service provider.
    /// </summary>
    public static IServiceCollection AddTemplateModel<TModel>(this IServiceCollection services)
        where TModel : class
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITemplateModelRegistration, TemplateModelRegistration<TModel>>());
        return services;
    }
}
