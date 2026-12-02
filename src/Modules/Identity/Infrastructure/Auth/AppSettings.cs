namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Bound from IConfiguration section "AppSettings".
/// BaseUrl is used to build email confirmation and password-reset links.
/// Set via appsettings.json (placeholder only) and overridden per environment.
/// </summary>
public sealed class AppSettings
{
    public string BaseUrl { get; init; } = string.Empty;
}
