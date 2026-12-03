using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by RegisterCommandHandler when a new user is created.
/// Consumed by Notifications module to send a welcome email.
/// Payload carries raw token + base URL so Notifications composes the final link.
/// </summary>
[EventTypeName("identity.user-registered")]
public sealed record UserRegisteredEvent(
    Guid UserId,
    string Email,
    string UserName,
    [property: OutboxEncrypted] string Token,
    string BaseUrl);
