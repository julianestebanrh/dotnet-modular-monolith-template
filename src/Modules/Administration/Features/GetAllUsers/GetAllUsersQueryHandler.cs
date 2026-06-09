using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

internal sealed class GetAllUsersQueryHandler(
    IUserManagementService userManagementService)
    : IQueryHandler<GetAllUsersQuery, IReadOnlyList<UserDto>>
{
    public async Task<ErrorOr<IReadOnlyList<UserDto>>> Handle(
        GetAllUsersQuery query, CancellationToken ct)
    {
        var users = await userManagementService.GetAllUsersAsync(ct);
        return ErrorOrFactory.From(users);
    }
}
