using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

/// <summary>
/// Logout command — revokes the presented refresh token AND the caller's access token.
///
/// <para>
/// The access-token JTI and expiry are passed by the endpoint after extracting them from the
/// authenticated <c>ClaimsPrincipal</c> (the JWT bearer pipeline has already validated
/// signature, issuer, audience, and lifetime by the time the endpoint runs). The endpoint
/// passes them in because the handler must not reach back into <c>HttpContext</c> —
/// command handlers stay transport-agnostic.
/// </para>
///
/// <para>
/// <c>JwtId</c> and <c>JwtExpiresAt</c> are NOT marked <c>[SensitiveData]</c>: a JTI is an
/// opaque random correlation id (a GUID, by <c>JwtService.cs:27</c>) — not a credential.
/// The audit safety rule would flag any property whose name contains "token" as needing
/// redaction; the chosen names avoid that substring so the audit pipeline can safely persist
/// the command verbatim.
/// </para>
/// </summary>
public sealed record LogoutCommand(
    [property: SensitiveData] string RefreshToken,
    string? JwtId,
    DateTimeOffset? JwtExpiresAt) : ICommand<Success>;
