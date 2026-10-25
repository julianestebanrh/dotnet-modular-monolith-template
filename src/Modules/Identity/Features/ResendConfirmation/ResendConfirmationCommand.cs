using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ResendConfirmation;

public sealed record ResendConfirmationCommand(string Email) : ICommand<Success>;
