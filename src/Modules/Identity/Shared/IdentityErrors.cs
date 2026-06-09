using ErrorOr;

namespace ModularMonolith.Modules.Identity.Shared;

internal static class IdentityErrors
{
    public static readonly Error InvalidCredentials =
        Error.Unauthorized("Identity.InvalidCredentials", "Invalid credentials");

    public static readonly Error EmailAlreadyExists =
        Error.Conflict("Identity.EmailAlreadyExists", "Email already registered");

    public static readonly Error EmailNotConfirmed =
        Error.Unauthorized("Identity.EmailNotConfirmed", "Invalid credentials");

    public static readonly Error InvalidRefreshToken =
        Error.Unauthorized("Identity.InvalidRefreshToken", "Invalid or expired refresh token");

    public static readonly Error UserNotFound =
        Error.NotFound("Identity.UserNotFound", "User not found");
}
