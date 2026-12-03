using FluentValidation.TestHelper;
using ModularMonolith.Modules.Identity.Features.ResendConfirmation;

namespace ModularMonolith.UnitTests.Identity;

public sealed class ResendConfirmationCommandValidatorTests
{
    private readonly ResendConfirmationCommandValidator _validator = new();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("@example.com")]
    [InlineData("user@")]
    public void Validate_InvalidEmail_RejectsInput(string email)
    {
        _validator.TestValidate(new ResendConfirmationCommand(email))
            .ShouldHaveValidationErrorFor(command => command.Email);
    }

    [Fact]
    public void Validate_ValidEmail_AcceptsInput()
    {
        _validator.TestValidate(new ResendConfirmationCommand("user@example.com"))
            .ShouldNotHaveAnyValidationErrors();
    }
}
