namespace ModularMonolith.Modules.Example.Application;

/// <summary>
/// Port for fire-and-forget item view tracking.
/// Intentionally void — callers MUST NOT await view tracking.
/// Implementations MUST swallow all exceptions so tracking never crashes the caller.
/// </summary>
public interface IItemViewTracker
{
    void Track(Guid itemId, Guid? userId);
}
