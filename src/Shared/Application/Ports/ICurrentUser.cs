namespace ModularMonolith.Shared.Application.Ports;

public interface ICurrentUser
{
    Guid UserId { get; }
    string Email { get; }
    bool IsAuthenticated { get; }
    bool HasPermission(string permission);
}
