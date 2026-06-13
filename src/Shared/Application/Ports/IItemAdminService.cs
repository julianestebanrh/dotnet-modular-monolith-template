using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.Shared.Application.Ports;

public interface IItemAdminService
{
    Task<PagedResult<ItemAdminDto>> GetAllItemsAsync(string? cursor, int pageSize, CancellationToken ct = default);
}

public sealed record ItemAdminDto(Guid Id, string Name, Guid UserId, string Status, DateTime CreatedAt);
