namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Bound from IConfiguration section "JwtSettings".
/// Secret MUST come from User Secrets (dev) or env var JwtSettings__Secret (prod).
/// NEVER store Secret in appsettings.json or any committed file.
/// </summary>
public sealed class JwtSettings
{
    public string Secret { get; init; } = string.Empty;
    public string Issuer { get; init; } = string.Empty;
    public string Audience { get; init; } = string.Empty;
    public int AccessTokenMinutes { get; init; } = 15;
    public int RefreshTokenDays { get; init; } = 7;
}
