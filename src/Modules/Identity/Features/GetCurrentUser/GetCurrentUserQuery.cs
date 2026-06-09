using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.GetCurrentUser;

public sealed record GetCurrentUserQuery() : IQuery<GetCurrentUserResponse>;

public sealed record GetCurrentUserResponse(
    Guid UserId,
    string Email,
    IReadOnlyList<string> Permissions);
