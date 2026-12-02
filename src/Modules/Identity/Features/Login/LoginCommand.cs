using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Login;

public sealed record LoginCommand(
    string Email,
    [property: SensitiveData] string Password) : ICommand<LoginResponse>;
