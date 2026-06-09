using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ForgotPassword;

public sealed record ForgotPasswordCommand(string Email) : ICommand<Success>;
