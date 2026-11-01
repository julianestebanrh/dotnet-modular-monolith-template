using FluentAssertions;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Exceptions;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Shared.Application.Ports;
using NSubstitute;

namespace ModularMonolith.UnitTests.Identity;

public sealed class TokenRevocationAvailabilityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CacheFailure_IsReportedAsUnavailable(bool write)
    {
        var cache = Substitute.For<ICacheService>();
        cache.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new InvalidOperationException("private-cache-detail")));
        cache.SetAsync(Arg.Any<string>(), true, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("private-cache-detail")));
        var sut = new TokenRevocationService(cache, TimeProvider.System);

        var act = () => Invoke(sut, write);
        var thrown = await act.Should().ThrowAsync<Exception>();
        thrown.Which.GetType().Name.Should().Be("TokenRevocationUnavailableException");
        thrown.Which.ToString().Should().NotContain("private-cache-detail").And.NotContain("private-jti");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallerCancellation_PropagatesEvenWhenCacheIgnoresToken(bool write)
    {
        var cache = PendingCache();
        var sut = new TokenRevocationService(cache, TimeProvider.System);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var act = () => Invoke(sut, write, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(3));
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_IsReportedAsUnavailableEvenWhenCacheIgnoresToken(bool write)
    {
        var sut = new TokenRevocationService(PendingCache(), TimeProvider.System);
        var act = () => Invoke(sut, write).WaitAsync(TimeSpan.FromSeconds(3));
        var thrown = await act.Should().ThrowAsync<Exception>();
        thrown.Which.GetType().Name.Should().Be("TokenRevocationUnavailableException");
    }

    [Fact]
    public async Task CacheFailure_LogsOnlyExceptionTypeWithoutKeyTokenOrExceptionObject()
    {
        var cache = Substitute.For<ICacheService>();
        cache.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new InvalidOperationException("private-cache-detail private-jti")));
        var logger = new CapturingLogger();
        var sut = new TokenRevocationService(cache, TimeProvider.System, logger);
        var act = () => sut.IsRevokedAsync("private-jti");
        await act.Should().ThrowAsync<TokenRevocationUnavailableException>();

        logger.Count.Should().Be(1);
        logger.Level.Should().Be(LogLevel.Error);
        logger.Message.Should().Contain(nameof(InvalidOperationException))
            .And.NotContain("private-cache-detail").And.NotContain("private-jti").And.NotContain("revoked-jti:");
        logger.Exception.Should().BeNull();
    }

    private sealed class CapturingLogger : ILogger<TokenRevocationService>
    {
        public int Count { get; private set; }
        public LogLevel Level { get; private set; }
        public string Message { get; private set; } = "";
        public Exception? Exception { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Count++;
            Level = logLevel;
            Message = formatter(state, exception);
            Exception = exception;
        }
    }

    private static ICacheService PendingCache()
    {
        var cache = Substitute.For<ICacheService>();
        cache.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource<bool>().Task);
        cache.SetAsync(Arg.Any<string>(), true, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource().Task);
        return cache;
    }

    private static Task Invoke(TokenRevocationService service, bool write, CancellationToken ct = default) =>
        write ? service.RevokeAsync("private-jti", DateTimeOffset.UtcNow.AddMinutes(5), ct)
            : service.IsRevokedAsync("private-jti", ct);
}
