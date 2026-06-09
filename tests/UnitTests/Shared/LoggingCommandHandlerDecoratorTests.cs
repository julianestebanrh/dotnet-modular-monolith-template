using ErrorOr;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Decorators;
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
}
