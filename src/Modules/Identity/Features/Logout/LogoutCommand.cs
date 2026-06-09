using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

public sealed record LogoutCommand(string RefreshToken) : ICommand<Success>;
