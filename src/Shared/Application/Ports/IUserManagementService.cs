using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.Shared.Application.Ports;

public interface IUserManagementService
{
    Task<PagedResult<UserDto>> GetAllUsersAsync(string? cursor, int pageSize, CancellationToken ct = default);
}

public sealed record UserDto(Guid Id, string Email, string UserName, IReadOnlyList<string> Roles, DateTime CreatedAt);
