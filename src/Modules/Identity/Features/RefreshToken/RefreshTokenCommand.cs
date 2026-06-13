using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.RefreshToken;

public sealed record RefreshTokenCommand(string RefreshToken) : ICommand<RefreshTokenResponse>;
