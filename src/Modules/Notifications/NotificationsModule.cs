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
        var smtpSection = configuration.GetSection("SmtpSettings");
        services.AddSingleton<IValidateOptions<SmtpSettings>, SmtpSettingsValidator>();
        services.AddSingleton<IOptionsChangeTokenSource<SmtpSettings>>(
            new ConfigurationChangeTokenSource<SmtpSettings>(smtpSection));
        services.AddOptions<SmtpSettings>()
            .Configure(settings =>
            {
                try
                {
                    smtpSection.Bind(settings);
                }
                catch (InvalidOperationException)
                {
                    // Binder exceptions (including inner exceptions) can echo configuration secrets.
                    throw new OptionsValidationException(Options.DefaultName, typeof(SmtpSettings),
                        ["SmtpSettings contains an invalid configuration value; check setting types."]);
                }
            })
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
