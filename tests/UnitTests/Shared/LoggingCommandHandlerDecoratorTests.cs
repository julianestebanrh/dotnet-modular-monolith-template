using ErrorOr;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pipeline;
using NSubstitute;

namespace ModularMonolith.UnitTests.Shared;

// Declared at namespace scope so Castle DynamicProxy can generate proxies for
// ICommandHandler<LoggingTestCommand, string> — private nested types are not accessible to the proxy generator.
internal sealed record LoggingTestCommand(string Value) : ICommand<string>;

public sealed class LoggingCommandHandlerDecoratorTests
{
    [Fact]
    public async Task Handle_Always_CallsInnerHandlerAndReturnsResult()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<LoggingTestCommand, string>>();
        var logger = Substitute.For<ILogger<LoggingCommandHandlerDecorator<LoggingTestCommand, string>>>();

        inner.Handle(Arg.Any<LoggingTestCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("result"));

        var decorator = new LoggingCommandHandlerDecorator<LoggingTestCommand, string>(inner, logger);
        var command = new LoggingTestCommand("value");

        // Act
        var result = await decorator.Handle(command, CancellationToken.None);

        // Assert — result is forwarded and inner handler was called
        result.IsError.Should().BeFalse();
        result.Value.Should().Be("result");

        await inner.Received(1).Handle(command, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenCommandFails_LogsErrorCodesButNeverDescriptions()
    {
        var inner = Substitute.For<ICommandHandler<LoggingTestCommand, string>>();
        var logger = new CapturingLogger<LoggingCommandHandlerDecorator<LoggingTestCommand, string>>();
        ErrorOr<string> failure = Error.Validation("Users.Invalid", "alice@example.com is not allowed");
        inner.Handle(Arg.Any<LoggingTestCommand>(), Arg.Any<CancellationToken>()).Returns(failure);
        var decorator = new LoggingCommandHandlerDecorator<LoggingTestCommand, string>(inner, logger);

        await decorator.Handle(new LoggingTestCommand("value"), CancellationToken.None);

        logger.Messages.Should().ContainSingle().Which.Should()
            .Contain("Users.Invalid").And.NotContain("alice@example.com");
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
