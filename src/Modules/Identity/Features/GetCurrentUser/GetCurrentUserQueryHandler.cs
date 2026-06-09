using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ErrorOr;
using Microsoft.AspNetCore.Http;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Features.GetCurrentUser;

internal sealed class GetCurrentUserQueryHandler(
    ICurrentUser currentUser,
    IHttpContextAccessor httpContextAccessor) : IQueryHandler<GetCurrentUserQuery, GetCurrentUserResponse>
{
    public Task<ErrorOr<GetCurrentUserResponse>> Handle(GetCurrentUserQuery query, CancellationToken ct)
    {
        // No DB hit — reads claims directly from the JWT principal
        var claims = httpContextAccessor.HttpContext?.User.Claims ?? [];

        var permissions = claims
            .Where(c => c.Type == "permissions")
            .Select(c => c.Value)
            .ToList()
            .AsReadOnly();

        var response = new GetCurrentUserResponse(
            currentUser.UserId,
            currentUser.Email,
            permissions);

        return Task.FromResult(ErrorOrFactory.From(response));
    }
}
