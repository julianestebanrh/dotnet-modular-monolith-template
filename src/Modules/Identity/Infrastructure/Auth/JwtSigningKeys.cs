using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// HS256 signing keys with a stable key id (<c>kid</c>) derived from the secret, so validation can pick the right key
/// while the current and previous secrets overlap during a rotation.
/// </summary>
internal static class JwtSigningKeys
{
    public static SymmetricSecurityKey Create(string secret) =>
        new(Encoding.UTF8.GetBytes(secret)) { KeyId = KeyIdOf(secret) };

    /// <summary>
    /// First 8 bytes of SHA-256(secret), hex. It discloses nothing a token holder could not already test offline
    /// against the HMAC itself.
    /// </summary>
    public static string KeyIdOf(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)))[..16];

    /// <summary>The current key first, then every previous key still accepted for validation.</summary>
    public static IReadOnlyList<SecurityKey> ValidationKeys(JwtSettings settings) =>
        [Create(settings.Secret), .. settings.PreviousSecrets.Select(Create)];
}
