namespace ModularMonolith.Modules.Identity.Features.Login;

public sealed record LoginResponse(
    string AccessToken,
    string RefreshToken,
    DateTime ExpiresAt);
