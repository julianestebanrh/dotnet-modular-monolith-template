using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Files.Infrastructure;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Modules.Files.Jobs;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Files;

public static class FilesModule
{
    public static IServiceCollection AddFilesModule(this IServiceCollection services, IConfiguration configuration)
    {
        // Evaluate at startup (rather than registration) so host configuration overrides apply.
        // Shared byte storage remains optional for hosts that do not include Files.
        services.AddOptions<StorageRequirement>()
            .Validate(_ => !string.IsNullOrWhiteSpace(configuration["Storage:Provider"]),
                "Files module requires Storage:Provider to be configured.")
            .ValidateOnStart();

        services.AddOptions<PdfRequirement>()
            .Validate(_ => !string.IsNullOrWhiteSpace(configuration["Pdf:Gotenberg:BaseUrl"]),
                "Files module requires Pdf:Gotenberg:BaseUrl to be configured.")
            .ValidateOnStart();
        services.AddOptions<FileGenerationOptions>()
            .Bind(configuration.GetSection("Files:Generation"))
            .Validate(options => options.ProcessingLeaseMinutes is >= 1 and <= 240,
                "Files:Generation:ProcessingLeaseMinutes must be between 1 and 240.")
            .ValidateOnStart();
        services.AddTemplateRendering(configuration);
        services.AddTransient<GenerateFileJob>();
        services.Scan(scan => scan
            .FromAssemblies(typeof(FilesModule).Assembly)
            .AddClasses(classes => classes.AssignableTo(typeof(IEventHandler<>)))
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        services.AddDbContext<FilesModuleDbContext>((sp, options) =>
        {
            options.UseNpgsql(configuration.GetConnectionString("appdb"), npgsql => npgsql.EnableRetryOnFailure())
                .UseSnakeCaseNamingConvention();
            options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>());
        });
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<FilesModuleDbContext>());
        services.AddScoped<IFileAccess, FileAccessService>();
        return services;
    }

    private sealed class StorageRequirement;
    private sealed class PdfRequirement;
}
