namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

public interface IJwtService
{
    /// <summary>
    /// Generates a signed JWT access token (15 min expiry).
    /// Permissions are emitted as individual "permissions" claims.
    /// Roles, when provided, are emitted as individual <see cref="System.Security.Claims.ClaimTypes.Role"/> claims.
    /// </summary>
    string GenerateAccessToken(
        Guid userId,
        string email,
        IEnumerable<string> permissions,
        IEnumerable<string>? roles = null);
}
