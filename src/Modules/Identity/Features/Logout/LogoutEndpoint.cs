using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ErrorOr;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

public sealed class LogoutEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("auth/logout", async (
            LogoutRequest request,
            ClaimsPrincipal user,
            ICommandHandler<LogoutCommand, Success> handler,
            CancellationToken ct) =>
        {
            // The bearer pipeline has already authenticated the principal by this point —
            // .RequireAuthorization() gates the endpoint, and OnTokenValidated has already
            // consulted the denylist. We just read the JTI + exp + sub claims off the
            // validated principal so the handler knows what access token to revoke
            // server-side AND so it can verify the presented refresh token actually belongs
            // to the caller (defence against a session-hijacker who happens to possess
            // someone else's raw refresh-token value but is themselves authenticated as a
            // different identity).
            var jwtId = user.FindFirstValue(JwtRegisteredClaimNames.Jti);
            DateTimeOffset? jwtExpiresAt = null;
            var expValue = user.FindFirstValue(JwtRegisteredClaimNames.Exp);
            if (!string.IsNullOrEmpty(expValue)
                && long.TryParse(expValue, out var unixSeconds))
            {
                jwtExpiresAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            }

            // CallerUserId: prefer the JWT-standard "sub" claim (the same claim JwtService
            // stamps the user id into, the same claim CurrentUserService.UserId resolves),
            // fall back to ClaimTypes.NameIdentifier for principals assembled by other
            // authentication schemes. If neither is present the caller is unauthenticated,
            // which the .RequireAuthorization() gate should already have rejected — but we
            // fall through with Guid.Empty and let the handler's ownership check treat the
            // presented refresh token as not-owned (defence in depth).
            var callerUserIdValue = user.FindFirstValue(JwtRegisteredClaimNames.Sub)
                                 ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
            _ = Guid.TryParse(callerUserIdValue, out var callerUserId);

            var command = new LogoutCommand(request.RefreshToken, jwtId, jwtExpiresAt, callerUserId);
            var result = await handler.Handle(command, ct);

            return result.Match(
                _ => TypedResults.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("Logout")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .RequireAuthorization();
    }
}

internal sealed record LogoutRequest(string RefreshToken);
