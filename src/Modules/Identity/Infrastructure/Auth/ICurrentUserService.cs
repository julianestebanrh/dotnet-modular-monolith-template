using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Identity module's concrete ICurrentUser port, backed by IHttpContextAccessor claims.
/// Registered as ICurrentUser in the DI container.
/// </summary>
public interface ICurrentUserService : ICurrentUser;
