using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.Modules.Notifications;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<SmtpSettings>, SmtpSettingsValidator>();
        services.AddOptions<SmtpSettings>()
            .Bind(configuration.GetSection("SmtpSettings"))
            .ValidateOnStart();
        services.AddScoped<MimeMessageFactory>();
        services.AddScoped<IMimeMessageTransport, SmtpMimeMessageTransport>();
        services.AddScoped<IEmailSender, MimeEmailSender>();
        services.AddTemplateRendering(configuration);
        services.AddTemplateModel<WelcomeEmailModel>();
        services.AddTemplateModel<EmailConfirmationModel>();
        services.AddTemplateModel<PasswordResetModel>();
        services.AddTemplateModel<DocumentDeliveryModel>();
        services.AddSingleton<IEmailComposer, EmailComposer>();

        // Register all IEventHandler<T> implementations in this assembly via Scrutor
        services.Scan(scan => scan
            .FromAssemblies(typeof(NotificationsModule).Assembly)
            .AddClasses(c => c.AssignableTo(typeof(IEventHandler<>)))
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        return services;
    }
}
