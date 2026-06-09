using ErrorOr;
using FluentValidation;
using FluentValidation.Results;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Decorators;
using NSubstitute;

namespace ModularMonolith.UnitTests.Shared;

// Declared at namespace scope so Castle DynamicProxy can generate proxies for
// ICommandHandler<TestCommand, string> — private nested types are not accessible to the proxy generator.
internal sealed record ValidationTestCommand(string Value) : ICommand<string>;

public sealed class ValidationCommandHandlerDecoratorTests
{
    [Fact]
    public async Task Handle_WhenValidationFails_ReturnsValidationError()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<ValidationTestCommand, string>>();
        var validator = Substitute.For<IValidator<ValidationTestCommand>>();

        validator.ValidateAsync(
                Arg.Any<ValidationContext<ValidationTestCommand>>(),
                Arg.Any<CancellationToken>())
            .Returns(new ValidationResult([
                new ValidationFailure("Value", "Value is required")
            ]));

        var decorator = new ValidationCommandHandlerDecorator<ValidationTestCommand, string>(
            inner,
            [validator]);

        var command = new ValidationTestCommand("");

        // Act
        var result = await decorator.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.Errors.Should().HaveCount(1);
        result.Errors[0].Type.Should().Be(ErrorType.Validation);
        result.Errors[0].Code.Should().Be("Value");

        await inner.DidNotReceive()
            .Handle(Arg.Any<ValidationTestCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenValidationPasses_CallsInnerHandler()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<ValidationTestCommand, string>>();
        var validator = Substitute.For<IValidator<ValidationTestCommand>>();

        validator.ValidateAsync(
                Arg.Any<ValidationContext<ValidationTestCommand>>(),
                Arg.Any<CancellationToken>())
            .Returns(new ValidationResult());

        inner.Handle(Arg.Any<ValidationTestCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        var decorator = new ValidationCommandHandlerDecorator<ValidationTestCommand, string>(
            inner,
            [validator]);

        var command = new ValidationTestCommand("hello");

        // Act
        var result = await decorator.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Should().Be("ok");

        await inner.Received(1).Handle(command, Arg.Any<CancellationToken>());
    }
}
