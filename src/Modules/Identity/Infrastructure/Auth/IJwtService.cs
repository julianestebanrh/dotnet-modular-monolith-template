namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

public interface IJwtService
{
    /// <summary>
    /// Generates a signed JWT access token (15 min expiry).
    /// Permissions are emitted as individual "permissions" claims.
    /// </summary>
    string GenerateAccessToken(Guid userId, string email, IEnumerable<string> permissions);
}
