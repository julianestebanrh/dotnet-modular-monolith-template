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
            // consulted the denylist. We just read the JTI + exp claims off the validated
            // principal so the handler knows what access token to revoke server-side.
            var jwtId = user.FindFirstValue(JwtRegisteredClaimNames.Jti);
            DateTimeOffset? jwtExpiresAt = null;
            var expValue = user.FindFirstValue(JwtRegisteredClaimNames.Exp);
            if (!string.IsNullOrEmpty(expValue)
                && long.TryParse(expValue, out var unixSeconds))
            {
                jwtExpiresAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            }

            var command = new LogoutCommand(request.RefreshToken, jwtId, jwtExpiresAt);
            var result = await handler.Handle(command, ct);

            return result.Match(
                _ => TypedResults.NoContent(),
                errors => errors.ToProblemDetails());
        })
        .WithTags("Auth")
        .WithName("Logout")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();
    }
}

internal sealed record LogoutRequest(string RefreshToken);
