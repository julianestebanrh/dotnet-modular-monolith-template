using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Register;

public sealed record RegisterCommand(
    string Email,
    [property: SensitiveData] string Password,
    string UserName) : ICommand<RegisterResponse>;

public sealed record RegisterResponse(Guid UserId);
