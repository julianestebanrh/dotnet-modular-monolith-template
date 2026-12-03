namespace ModularMonolith.Shared.Infrastructure.Inbox;

public interface IInboxService
{
    Task<bool> IsProcessedAsync(Guid messageId, string handlerType, CancellationToken ct = default);
    Task MarkProcessedAsync(Guid messageId, string handlerType, DateTime processedAtUtc, CancellationToken ct = default);
}
