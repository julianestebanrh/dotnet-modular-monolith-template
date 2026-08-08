using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ResetPassword;

public sealed record ResetPasswordCommand(
    string Email,
    [property: SensitiveData] string Token,
    [property: SensitiveData] string NewPassword) : ICommand<Success>;
