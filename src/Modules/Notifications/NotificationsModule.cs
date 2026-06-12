using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Notifications;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SmtpSettings>(configuration.GetSection("SmtpSettings"));
        services.AddScoped<IEmailSender, SmtpEmailSender>();

        // Register all IEventHandler<T> implementations in this assembly via Scrutor
        services.Scan(scan => scan
            .FromAssemblies(typeof(NotificationsModule).Assembly)
            .AddClasses(c => c.AssignableTo(typeof(IEventHandler<>)))
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        return services;
    }
}
