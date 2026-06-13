using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Login;

public sealed record LoginCommand(
    string Email,
    string Password) : ICommand<LoginResponse>;
