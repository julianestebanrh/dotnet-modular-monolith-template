namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Bound from IConfiguration section "JwtSettings".
/// Secret MUST come from User Secrets (dev) or env var JwtSettings__Secret (prod).
/// NEVER store Secret in appsettings.json or any committed file.
/// </summary>
public sealed class JwtSettings
{
    public string Secret { get; init; } = string.Empty;

    /// <summary>
    /// Earlier signing secrets still accepted for validation (never for signing) during a key rotation. Move the old
    /// <see cref="Secret"/> here, deploy the new one, and remove it once AccessTokenMinutes have passed.
    /// Supply them like the secret: JwtSettings__PreviousSecrets__0, never in a committed file.
    /// </summary>
    public string[] PreviousSecrets { get; init; } = [];
    public string Issuer { get; init; } = string.Empty;
    public string Audience { get; init; } = string.Empty;
    public int AccessTokenMinutes { get; init; } = 15;
    public int RefreshTokenDays { get; init; } = 7;
}
