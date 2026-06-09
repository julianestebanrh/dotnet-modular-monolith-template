namespace ModularMonolith.Shared.Application.Ports;

public interface IUserManagementService
{
    Task<IReadOnlyList<UserDto>> GetAllUsersAsync(CancellationToken ct = default);
}

public sealed record UserDto(Guid Id, string Email, string UserName, IReadOnlyList<string> Roles);
