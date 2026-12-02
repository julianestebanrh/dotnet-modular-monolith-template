#if (IncludePdf)
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ModularMonolith.IntegrationTests.Infrastructure;

internal static class PdfTestServices
{
    public static void RemoveGotenbergReadinessCheck(this IServiceCollection services) =>
        services.PostConfigure<HealthCheckServiceOptions>(options =>
        {
            foreach (var check in options.Registrations.Where(check => check.Name == "gotenberg").ToArray())
                options.Registrations.Remove(check);
        });
}
#endif
