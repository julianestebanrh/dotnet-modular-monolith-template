namespace ModularMonolith.Shared.Infrastructure.Auditing;

public sealed class AuditLog
{
    private AuditLog() { }

    public Guid Id { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string EntityType { get; private set; } = string.Empty;
    public string EntityId { get; private set; } = string.Empty;
    public string? UserId { get; private set; }
    public string? Data { get; private set; }
    public DateTime OccurredAt { get; private set; }

    public static AuditLog Create(
        string action,
        string entityType,
        string entityId,
        string? userId,
        string? data)
    {
        return new AuditLog
        {
            Id = Guid.NewGuid(),
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            UserId = userId,
            Data = data,
            OccurredAt = DateTime.UtcNow
        };
    }
}
