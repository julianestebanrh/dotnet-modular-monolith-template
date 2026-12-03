using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Shared.Infrastructure.Metrics;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class UserRegisteredMetricTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task SuccessfulRegistration_IncrementsTheCounterOnce_AndRejectedOnesDoNot()
    {
        long registered = 0;
        using var scope = fixture.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ModularMonolithMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory)
                && instrument.Name == "modular_monolith.users.registered")
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref registered, value));
        listener.Start();

        var email = $"metric_{Guid.NewGuid():N}@example.com";
        var request = new { email, password = "Password1!", userName = $"user_{Guid.NewGuid():N}" };

        using var created = await fixture.Client.PostAsJsonAsync("api/v1/auth/register", request);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        Interlocked.Read(ref registered).Should().Be(1);

        using var duplicate = await fixture.Client.PostAsJsonAsync("api/v1/auth/register", request);
        duplicate.IsSuccessStatusCode.Should().BeFalse();
        using var invalid = await fixture.Client.PostAsJsonAsync("api/v1/auth/register",
            new { email = "not-an-email", password = "x", userName = "" });
        invalid.IsSuccessStatusCode.Should().BeFalse();
        Interlocked.Read(ref registered).Should().Be(1, "rejected registrations are not registered users");
    }
}
