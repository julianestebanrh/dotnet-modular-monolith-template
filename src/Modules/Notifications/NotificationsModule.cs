using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;
using ModularMonolith.Shared.Application.Abstractions;
#if (Saga)
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Notifications.Infrastructure.Persistence;
using ModularMonolith.Shared.Infrastructure.Outbox;
#endif

namespace ModularMonolith.Modules.Notifications;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
#if (Saga)
        // DbContext — provides IOutboxContext so handlers can emit cross-module events
        // No interceptor needed: Notifications has no domain aggregates with domain events
        services.AddDbContext<NotificationsModuleDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("appdb"))
                   .UseSnakeCaseNamingConvention());

        // CRITICAL: forward IOutboxContext to Notifications' DbContext so ProcessOutboxMessagesJob discovers it
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<NotificationsModuleDbContext>());
#endif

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
