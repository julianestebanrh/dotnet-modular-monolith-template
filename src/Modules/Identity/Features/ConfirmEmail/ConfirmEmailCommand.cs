using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ConfirmEmail;

public sealed record ConfirmEmailCommand(
    string Email,
    [property: SensitiveData] string Token) : ICommand<Success>;
