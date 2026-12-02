using FluentValidation;

namespace ModularMonolith.Modules.Certificates.Features.CreateCertificate;

internal sealed class CreateCertificateCommandValidator : AbstractValidator<CreateCertificateCommand>
{
    public CreateCertificateCommandValidator()
    {
        RuleFor(x => x.RecipientName)
            .NotEmpty().WithMessage("'Recipient Name' must not be empty.")
            .MaximumLength(200).WithMessage("The length of 'Recipient Name' must be 200 characters or fewer. You entered {TotalLength} characters.");
        RuleFor(x => x.Title)
            .NotEmpty().WithMessage("'Title' must not be empty.")
            .MaximumLength(200).WithMessage("The length of 'Title' must be 200 characters or fewer. You entered {TotalLength} characters.");
    }
}
