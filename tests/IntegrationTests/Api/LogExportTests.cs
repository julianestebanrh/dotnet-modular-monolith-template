using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.IntegrationTests.Infrastructure;
using OpenTelemetry.Logs;

namespace ModularMonolith.IntegrationTests.Api;

/// <summary>
/// Serilog owns the host's logging, but every event must also reach the Microsoft logger providers that remain
/// registered — above all the OpenTelemetry provider, which exports logs over OTLP. Without
/// <c>writeToProviders: true</c> UseSerilog bypasses that provider and OTLP receives traces and metrics but no logs.
/// </summary>
[Collection("Integration")]
public sealed class LogExportTests(IntegrationTestFixture fixture)
{
    [Fact]
    public void OpenTelemetryLoggerProvider_IsRegistered()
    {
        fixture.Factory.Services.GetServices<ILoggerProvider>()
            .Should().Contain(provider => provider is OpenTelemetryLoggerProvider);
    }

    [Fact]
    public async Task HostLogEvents_ReachRegisteredLoggerProviders()
    {
        var capture = new CapturingProvider();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(capture)));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        await PollHelper.WaitUntilAsync(
            () => Task.FromResult(capture.Messages.Any(message => message.Contains("/health/live", StringComparison.Ordinal))),
            timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private sealed class CapturingProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);
        public void Dispose() { }
    }

    private sealed class CapturingLogger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
    }
}
