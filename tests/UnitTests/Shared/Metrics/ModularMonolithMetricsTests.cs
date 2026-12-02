using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Metrics;

namespace ModularMonolith.UnitTests.Shared.Metrics;

public sealed class ModularMonolithMetricsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly ServiceProvider _provider;
    private readonly MutableTimeProvider _time = new(Now);
    private readonly ModularMonolithMetrics _metrics;
    private readonly MeterListener _listener = new();
    private readonly List<(string Name, double Value, string? Context)> _measurements = [];

    public ModularMonolithMetricsTests()
    {
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ModularMonolithMetrics>();
        _provider = services.BuildServiceProvider();
        _metrics = _provider.GetRequiredService<ModularMonolithMetrics>();

        // Scope the listener to this test's meter: the factory gives every provider its own Meter scope.
        var factory = _provider.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == ModularMonolithMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>(Capture);
        _listener.SetMeasurementEventCallback<double>(Capture);
        _listener.Start();
    }

    [Fact]
    public void OutboxCounters_AreTaggedWithTheOwningContext()
    {
        _metrics.RecordOutboxMessageProcessed("identity");
        _metrics.RecordOutboxMessageRetried("identity");
        _metrics.RecordOutboxMessageFailed("example");

        _measurements.Should().BeEquivalentTo(new (string, double, string?)[]
        {
            ("modular_monolith.outbox.processed", 1, "identity"),
            ("modular_monolith.outbox.retried", 1, "identity"),
            ("modular_monolith.outbox.failed", 1, "example")
        });
    }

    [Fact]
    public void RecordOutboxPass_PublishesBacklogAgeLastPassAndDuration()
    {
        _metrics.RecordOutboxPass("identity", TimeSpan.FromMilliseconds(250), pending: 7, oldestPendingUtc: Now.AddSeconds(-90));
        _time.Advance(TimeSpan.FromSeconds(30));
        _measurements.Clear();

        _listener.RecordObservableInstruments();

        _measurements.Should().BeEquivalentTo(new (string, double, string?)[]
        {
            ("modular_monolith.outbox.pending", 7, "identity"),
            // 90 s old when observed at the pass; the processor has been silent for 30 s since, so the age keeps growing.
            ("modular_monolith.outbox.oldest_pending_age", 120, "identity"),
            ("modular_monolith.outbox.last_pass_timestamp", new DateTimeOffset(Now).ToUnixTimeSeconds(), "identity")
        });
    }

    [Fact]
    public void RecordOutboxPass_RecordsDurationInSeconds()
    {
        _metrics.RecordOutboxPass("identity", TimeSpan.FromMilliseconds(250), pending: 0, oldestPendingUtc: null);

        _measurements.Should().ContainSingle(m => m.Name == "modular_monolith.outbox.pass.duration")
            .Which.Value.Should().BeApproximately(0.25, 0.0001);
    }

    [Fact]
    public void EmptyBacklog_ReportsZeroPendingAndZeroAge()
    {
        _metrics.RecordOutboxPass("identity", TimeSpan.Zero, pending: 0, oldestPendingUtc: null);
        _measurements.Clear();

        _listener.RecordObservableInstruments();

        _measurements.Should().Contain(("modular_monolith.outbox.pending", 0d, "identity"));
        _measurements.Should().Contain(("modular_monolith.outbox.oldest_pending_age", 0d, "identity"));
    }

    [Fact]
    public void RecordOutboxPass_ReplacesThePreviousSnapshotOfTheSameContext()
    {
        _metrics.RecordOutboxPass("identity", TimeSpan.Zero, pending: 9, oldestPendingUtc: Now);
        _metrics.RecordOutboxPass("identity", TimeSpan.Zero, pending: 2, oldestPendingUtc: Now);
        _measurements.Clear();

        _listener.RecordObservableInstruments();

        _measurements.Where(m => m.Name == "modular_monolith.outbox.pending")
            .Should().ContainSingle().Which.Value.Should().Be(2);
    }

    [Fact]
    public void AddOutboxProcessor_RegistersTheMetricsAsASingleton()
    {
        var services = new ServiceCollection();
        services.AddOutboxProcessor();

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(ModularMonolithMetrics) && d.Lifetime == ServiceLifetime.Singleton);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _provider.Dispose();
    }

    private void Capture<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        where T : struct
    {
        string? context = null;
        foreach (var tag in tags)
            if (tag.Key == "context")
                context = tag.Value as string;
        _measurements.Add((instrument.Name, Convert.ToDouble(value, CultureInfo.InvariantCulture), context));
    }

    private sealed class MutableTimeProvider(DateTime utcNow) : TimeProvider
    {
        private DateTimeOffset _now = new(utcNow, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
