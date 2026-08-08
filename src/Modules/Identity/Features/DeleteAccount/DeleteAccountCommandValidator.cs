using FluentValidation;

namespace ModularMonolith.Modules.Identity.Features.DeleteAccount;

/// <summary>
/// DeleteAccountCommand has no fields today — the acting user is resolved
/// via <c>ICurrentUser.UserId</c> in the handler. This validator exists so
/// the pipeline behavior (logging + audit-by-default) is consistent with
/// every other command; if a body field is added later, validation rules
/// land here.
/// </summary>
internal sealed class DeleteAccountCommandValidator : AbstractValidator<DeleteAccountCommand>
{
    public DeleteAccountCommandValidator()
    {
    }
}