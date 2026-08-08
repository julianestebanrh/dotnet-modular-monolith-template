using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.RefreshToken;

public sealed record RefreshTokenCommand(
    [property: SensitiveData] string RefreshToken) : ICommand<RefreshTokenResponse>;
