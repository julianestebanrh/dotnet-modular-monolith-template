using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

internal sealed class GetAllUsersQueryHandler(
    IUserManagementService userManagementService)
    : IQueryHandler<GetAllUsersQuery, PagedResult<UserDto>>
{
    public async Task<ErrorOr<PagedResult<UserDto>>> Handle(
        GetAllUsersQuery query, CancellationToken ct)
    {
        var result = await userManagementService.GetAllUsersAsync(query.Cursor, query.PageSize, ct);
        return ErrorOrFactory.From(result);
    }
}
