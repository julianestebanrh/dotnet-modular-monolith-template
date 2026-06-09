namespace ModularMonolith.Shared.Domain;

/// <summary>
/// Entities implementing this interface get CreatedAt/UpdatedAt set automatically
/// by <c>BaseModuleDbContext.UpdateAuditTimestamps()</c> on every SaveChangesAsync.
/// Never set these properties manually in domain methods.
/// </summary>
public interface IAuditable
{
    DateTime CreatedAt { get; }
    DateTime UpdatedAt { get; }
}
