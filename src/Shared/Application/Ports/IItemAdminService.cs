namespace ModularMonolith.Shared.Application.Ports;

public interface IItemAdminService
{
    Task<IReadOnlyList<ItemAdminDto>> GetAllItemsAsync(CancellationToken ct = default);
}

public sealed record ItemAdminDto(Guid Id, string Name, Guid UserId, string Status, DateTime CreatedAt);
