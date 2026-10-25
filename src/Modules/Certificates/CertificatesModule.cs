using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Certificates.Features.CreateCertificate;
using ModularMonolith.Modules.Certificates.Features.DownloadCertificate;
using ModularMonolith.Modules.Certificates.Features.GetCertificate;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Modules.Certificates.Pdf;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Certificates;

public static class CertificatesModule
{
    public static IServiceCollection AddCertificatesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<CertificatesModuleDbContext>((sp, options) =>
        {
            options.UseNpgsql(configuration.GetConnectionString("appdb"), npgsql => npgsql.EnableRetryOnFailure())
                .UseSnakeCaseNamingConvention();
            options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>());
        });
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<CertificatesModuleDbContext>());
        services.AddScoped<IValidator<CreateCertificateCommand>, CreateCertificateCommandValidator>();
        services.AddCommandHandler<CreateCertificateCommand, CreateCertificateResponse, CreateCertificateCommandHandler>();
        services.AddQueryHandler<GetCertificateQuery, GetCertificateResponse, GetCertificateQueryHandler>();
        services.AddQueryHandler<DownloadCertificateQuery, Stream, DownloadCertificateQueryHandler>();

        services.Scan(scan => scan
            .FromAssemblies(typeof(CertificatesModule).Assembly)
            .AddClasses(classes => classes.AssignableTo(typeof(IEventHandler<>)))
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        services.AddSingleton<IPdfTemplate, CertificatePdfTemplate>();
        services.AddScoped<CertificatePdfModelProvider>();
        services.AddScoped<IPdfModelProvider<CertificateModel>>(sp => sp.GetRequiredService<CertificatePdfModelProvider>());
        services.AddScoped<IPdfModelProvider>(sp => sp.GetRequiredService<CertificatePdfModelProvider>());
        services.AddTemplateModel<CertificateModel>();

        services.AddEndpoints(typeof(CertificatesModule).Assembly);
        return services;
    }
}
