using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

public sealed record GetAllUsersQuery(string? Cursor, int PageSize = 20)
    : ICacheableQuery<PagedResult<UserDto>>
{
    public string CacheKey => $"admin:users:{Cursor ?? "start"}:{PageSize}";
    public TimeSpan CacheDuration => TimeSpan.FromMinutes(5);
}
