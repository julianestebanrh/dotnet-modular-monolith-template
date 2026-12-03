using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

internal sealed class JwtService(IOptions<JwtSettings> settings, TimeProvider timeProvider) : IJwtService
{
    private readonly JwtSettings _settings = settings.Value;

    public string GenerateAccessToken(
        Guid userId,
        string email,
        IEnumerable<string> permissions,
        IEnumerable<string>? roles = null)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        // The kid header lets validators pick the current key while previous ones are still accepted.
        var key = JwtSigningKeys.Create(_settings.Secret);
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.Email, email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Iat,
                new DateTimeOffset(utcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ClaimValueTypes.Integer64)
        };

        // Each permission is a separate claim — consumed by PermissionAuthorizationPolicyProvider
        claims.AddRange(permissions.Select(p => new Claim("permissions", p)));

        // Role claims — consumed by ClaimsPrincipal.IsInRole() (e.g. HangfireRoleAuthorizationFilter)
        if (roles is not null)
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            notBefore: utcNow,
            expires: utcNow.AddMinutes(_settings.AccessTokenMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
