namespace ModularMonolith.Shared.Application.Abstractions;

/// <summary>
/// Marker interface. Commands implementing this will be logged by the AuditCommandHandlerDecorator.
/// </summary>
public interface IAuditableCommand;
