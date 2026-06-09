using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ConfirmEmail;

public sealed record ConfirmEmailCommand(
    string Email,
    string Token) : ICommand<Success>;
