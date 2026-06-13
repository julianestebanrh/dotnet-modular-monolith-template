using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

public sealed record GetAllUsersQuery(string? Cursor, int PageSize = 20) : IQuery<PagedResult<UserDto>>;
