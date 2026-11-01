using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModularMonolith.Api.Middleware;
using ModularMonolith.Shared.Application.Exceptions;

namespace ModularMonolith.UnitTests.Api;

public sealed class TokenRevocationExceptionMappingTests
{
    [Fact]
    public async Task DenylistUnavailable_Returns503ProblemAndRetryAfter()
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var sut = new GlobalExceptionHandlerMiddleware(_ => throw new TokenRevocationUnavailableException(),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);
        await sut.InvokeAsync(context);
        context.Response.StatusCode.Should().Be(503);
        context.Response.ContentType.Should().StartWith("application/problem+json");
        context.Response.Headers.RetryAfter.ToString().Should().Be("1");
    }

    [Fact]
    public async Task RequestCancellation_PropagatesWithout503()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var context = new DefaultHttpContext { RequestAborted = cancellation.Token };
        var sut = new GlobalExceptionHandlerMiddleware(_ => throw new OperationCanceledException(cancellation.Token),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);
        var act = () => sut.InvokeAsync(context);
        await act.Should().ThrowAsync<OperationCanceledException>();
        context.Response.StatusCode.Should().Be(200);
        context.Response.Headers.RetryAfter.Count.Should().Be(0);
    }

    [Fact]
    public async Task RequestCancellation_DoesNotLogAnUnhandledError()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var context = new DefaultHttpContext { RequestAborted = cancellation.Token };
        var logger = new CapturingLogger();
        var sut = new GlobalExceptionHandlerMiddleware(_ => throw new OperationCanceledException(cancellation.Token), logger);

        var act = () => sut.InvokeAsync(context);

        await act.Should().ThrowAsync<OperationCanceledException>();
        logger.Levels.Should().BeEmpty();
    }

    [Fact]
    public async Task UnrelatedFailure_PreservesGeneric500WithoutExceptionDetail()
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var sut = new GlobalExceptionHandlerMiddleware(_ => throw new InvalidOperationException("private-detail"),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);
        await sut.InvokeAsync(context);
        context.Response.StatusCode.Should().Be(500);
        context.Response.Headers.RetryAfter.Count.Should().Be(0);
        body.Position = 0;
        using var reader = new StreamReader(body);
        (await reader.ReadToEndAsync()).Should().NotContain("private-detail");
    }

    private sealed class CapturingLogger : ILogger<GlobalExceptionHandlerMiddleware>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}
