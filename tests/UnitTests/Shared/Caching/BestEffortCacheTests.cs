using System.Diagnostics;
using ErrorOr;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.UnitTests.Shared.Caching;

public sealed class BestEffortCacheTests
{
    [Theory]
    [InlineData("get", false)]
    [InlineData("set", false)]
    [InlineData("remove", false)]
    [InlineData("exists", false)]
    [InlineData("get", true)]
    [InlineData("set", true)]
    [InlineData("remove", true)]
    [InlineData("exists", true)]
    public async Task FailureOrUncooperativeTimeout_IsMissOrNoOpAndBounded(string operation, bool hang)
    {
        var inner = new TestCache { Fail = !hang, Hang = hang };
        using var provider = Provider(inner);
        var cache = provider.GetRequiredKeyedService<ICacheService>("best-effort");
        var timer = Stopwatch.StartNew();
        await Invoke(cache, operation);
        timer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        inner.Calls.Should().Be(1);
        // A get failure also prevents the following write from paying another Redis timeout.
        await cache.SetAsync("private-key", "private-value");
        inner.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentFirstFailures_OpenTheBreakerAndLogExactlyOnce()
    {
        var inner = new TestCache { Fail = true };
        var logs = new CaptureLogs();
        using var provider = Provider(inner, new TestClock(), logs);
        var cache = provider.GetRequiredKeyedService<ICacheService>("best-effort");

        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => Invoke(cache, "get"))));

        logs.Entries.Should().ContainSingle();
        var callsAfterOpening = inner.Calls;
        await Invoke(cache, "get");
        inner.Calls.Should().Be(callsAfterOpening);
    }

    [Fact]
    public async Task Breaker_SkipsParallelCallsUntilExactCooldownThenRecovers()
    {
        var inner = new TestCache { Fail = true };
        var clock = new TestClock();
        var logs = new CaptureLogs();
        using var provider = Provider(inner, clock, logs);
        var cache = provider.GetRequiredKeyedService<ICacheService>("best-effort");
        (await cache.GetAsync<string>("private-key")).Should().BeNull();
        inner.Calls.Should().Be(1);
        clock.Advance(TimeSpan.FromSeconds(30) - TimeSpan.FromTicks(1));
        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => Invoke(cache, "get"))));
        inner.Calls.Should().Be(1);
        logs.Entries.Should().ContainSingle();
        clock.Advance(TimeSpan.FromTicks(1));
        await Invoke(cache, "get");
        inner.Calls.Should().Be(2);
        logs.Entries.Should().HaveCount(2);
        foreach (var entry in logs.Entries)
        {
            entry.Level.Should().Be(LogLevel.Warning);
            entry.Exception.Should().BeNull();
            entry.Message.Should().Contain(nameof(InvalidOperationException))
                .And.NotContain("private-key").And.NotContain("private-value").And.NotContain("private-error");
        }
        inner.Fail = false;
        clock.Advance(TimeSpan.FromSeconds(30));
        await cache.SetAsync("private-key", "private-value", TimeSpan.FromMinutes(2));
        (await cache.GetAsync<string>("private-key")).Should().Be("private-value");
        (await cache.ExistsAsync("private-key")).Should().BeTrue();
        await cache.RemoveAsync("private-key");
        (await cache.GetAsync<string>("private-key")).Should().BeNull();
        inner.Expiry.Should().Be(TimeSpan.FromMinutes(2));
        logs.Entries.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("get")]
    [InlineData("set")]
    [InlineData("remove")]
    [InlineData("exists")]
    public async Task CallerCancellation_PropagatesWithoutOpeningBreaker(string operation)
    {
        var inner = new TestCache { Hang = true };
        using var provider = Provider(inner);
        var cache = provider.GetRequiredKeyedService<ICacheService>("best-effort");
        using var cts = new CancellationTokenSource();
        var pending = Invoke(cache, operation, cts.Token);
        cts.Cancel();
        var act = () => pending;
        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(cts.Token);
        inner.Hang = false;
        await cache.SetAsync("private-key", "private-value");
        inner.Calls.Should().Be(2);
    }

    [Fact]
    public async Task AlreadyCanceledCaller_PropagatesEvenWhenBreakerIsOpen()
    {
        var inner = new TestCache { Fail = true };
        using var provider = Provider(inner);
        var cache = provider.GetRequiredKeyedService<ICacheService>("best-effort");
        await Invoke(cache, "get");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = () => cache.GetAsync<string>("private-key", cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        inner.Calls.Should().Be(1);
    }

    [Fact]
    public async Task RegisteredQueryPipeline_ReturnsFreshHandlerResultWhenCacheFails()
    {
        using var provider = Provider(new TestCache { Fail = true });
        using var scope = provider.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<IQueryHandler<TestQuery, string>>();
        var result = await handler.Handle(new TestQuery(), CancellationToken.None);
        result.IsError.Should().BeFalse();
        result.Value.Should().Be("fresh-result");
    }

    [Fact]
    public async Task RegisteredQueryPipeline_HealthyHitStillBypassesHandler()
    {
        using var provider = Provider(new TestCache());
        using var scope = provider.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<IQueryHandler<TestQuery, string>>();
        (await handler.Handle(new TestQuery(), CancellationToken.None)).Value.Should().Be("fresh-result");
        (await handler.Handle(new TestQuery(), CancellationToken.None)).Value.Should().Be("fresh-result");
        scope.ServiceProvider.GetRequiredService<TestHandler>().Calls.Should().Be(1);
    }

    private static async Task Invoke(ICacheService cache, string operation, CancellationToken ct = default)
    {
        switch (operation)
        {
            case "get": (await cache.GetAsync<string>("private-key", ct)).Should().BeNull(); break;
            case "exists": (await cache.ExistsAsync("private-key", ct)).Should().BeFalse(); break;
            case "set": await cache.SetAsync("private-key", "private-value", ct: ct); break;
            case "remove": await cache.RemoveAsync("private-key", ct); break;
        }
    }

    private static ServiceProvider Provider(TestCache inner, TimeProvider? clock = null, CaptureLogs? logs = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => { if (logs is not null) builder.AddProvider(logs); });
        services.AddSingleton(clock ?? TimeProvider.System);
        services.AddCacheInfrastructure(new ConfigurationBuilder().Build());
        services.Replace(ServiceDescriptor.Singleton<ICacheService>(inner));
        services.AddCachedQueryHandler<TestQuery, string, TestHandler>();
        return services.BuildServiceProvider();
    }

    public sealed record TestQuery : ICacheableQuery<string>
    {
        public string CacheKey => "private-key";
        public TimeSpan CacheDuration => TimeSpan.FromMinutes(5);
    }
    public sealed class TestHandler : IQueryHandler<TestQuery, string>
    {
        public int Calls { get; private set; }
        public Task<ErrorOr<string>> Handle(TestQuery query, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<ErrorOr<string>>("fresh-result");
        }
    }
    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }
    private sealed class TestCache : ICacheService
    {
        public bool Fail { get; set; }
        public bool Hang { get; set; }
        public int Calls;
        public TimeSpan? Expiry { get; private set; }
        private object? _value;
        private Task<T> Result<T>(T value)
        {
            Interlocked.Increment(ref Calls);
            if (Fail) throw new InvalidOperationException("private-error private-key private-value");
            return Hang ? new TaskCompletionSource<T>().Task : Task.FromResult(value);
        }
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Result(_value is T value ? value : default);
        public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken ct = default)
        {
            await Result(true);
            _value = value;
            Expiry = expiry;
        }
        public async Task RemoveAsync(string key, CancellationToken ct = default) { await Result(true); _value = null; }
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Result(_value is not null);
    }
    private sealed class CaptureLogs : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { if (IsEnabled(logLevel)) Entries.Add((logLevel, formatter(state, exception), exception)); }
        public void Dispose() { }
    }
}
