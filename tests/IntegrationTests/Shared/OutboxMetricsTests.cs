using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Shared;

[Collection("Integration")]
public sealed class OutboxMetricsTests(IntegrationTestFixture fixture)
{
    // The fixture host also runs the recurring processor, so these tests assert "at least" what they caused.

    [Fact]
    public async Task ProcessedMessage_IncrementsProcessedCounter_AndPublishesBacklogSnapshot()
    {
        using var capture = Capture(fixture);
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        db.OutboxMessages.Add(OutboxMessage.Create(
            new UserRegisteredEvent(Guid.NewGuid(), $"metrics_{Guid.NewGuid():N}@example.com", "Metrics user", "token", "https://example.com"),
            DateTime.UtcNow));
        await db.SaveChangesAsync();

        await PollHelper.WaitUntilAsync(async () =>
        {
            await scope.ServiceProvider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();
            return capture.Sum("modular_monolith.outbox.processed", "identity") >= 1;
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));

        capture.Sum("modular_monolith.outbox.pass.duration", "identity").Should().BeGreaterThan(0);
        capture.Listener.RecordObservableInstruments();
        capture.Last("modular_monolith.outbox.pending", "identity").Should().BeGreaterThanOrEqualTo(0);
        capture.Last("modular_monolith.outbox.last_pass_timestamp", "identity")
            .Should().BeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task UnresolvableMessage_IncrementsFailedCounter()
    {
        using var capture = Capture(fixture);
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = $"tests.metrics.unknown-{Guid.NewGuid():N}",
            Content = "{}",
            OccurredOnUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        await PollHelper.WaitUntilAsync(async () =>
        {
            await scope.ServiceProvider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();
            return capture.Sum("modular_monolith.outbox.failed", "identity") >= 1;
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private static MetricCapture Capture(IntegrationTestFixture fixture)
    {
        using var scope = fixture.CreateScope();
        return new MetricCapture(scope.ServiceProvider.GetRequiredService<IMeterFactory>());
    }

    private sealed class MetricCapture : IDisposable
    {
        private readonly ConcurrentQueue<(string Name, double Value, string? Context)> _measurements = new();

        public MetricCapture(IMeterFactory factory)
        {
            Listener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == ModularMonolithMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                        listener.EnableMeasurementEvents(instrument);
                }
            };
            Listener.SetMeasurementEventCallback<long>(Record);
            Listener.SetMeasurementEventCallback<double>(Record);
            Listener.Start();
        }

        public MeterListener Listener { get; }

        public double Sum(string name, string context) =>
            _measurements.Where(m => m.Name == name && m.Context == context).Sum(m => m.Value);

        public double Last(string name, string context) =>
            _measurements.Last(m => m.Name == name && m.Context == context).Value;

        public void Dispose() => Listener.Dispose();

        private void Record<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
            where T : struct
        {
            string? context = null;
            foreach (var tag in tags)
                if (tag.Key == "context")
                    context = tag.Value as string;
            _measurements.Enqueue((instrument.Name, Convert.ToDouble(value, CultureInfo.InvariantCulture), context));
        }
    }
}
