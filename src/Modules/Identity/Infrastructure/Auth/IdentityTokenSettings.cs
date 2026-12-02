namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Lifetimes in minutes, bound from the "IdentityTokens" configuration section.
/// Each value must be between 1 and 1440 (one day).
/// </summary>
internal sealed class IdentityTokenSettings
{
    public int EmailConfirmationMinutes { get; init; } = 15;
    public int PasswordResetMinutes { get; init; } = 60;
}
