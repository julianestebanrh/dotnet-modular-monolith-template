using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ModularMonolith.Shared.Infrastructure.Pdf;

internal sealed class GotenbergHealthCheck(IHttpClientFactory factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = factory.CreateClient("GotenbergHealth");
            using var response = await client.GetAsync("health", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded("PDF service is unavailable.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return HealthCheckResult.Degraded("PDF service is unavailable."); }
        catch (HttpRequestException)
        { return HealthCheckResult.Degraded("PDF service is unavailable."); }
    }
}
