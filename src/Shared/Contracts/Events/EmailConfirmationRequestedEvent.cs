using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by RegisterCommandHandler alongside UserRegisteredEvent.
/// Consumed by Notifications module to send email confirmation link.
/// </summary>
[EventTypeName("identity.email-confirmation-requested")]
public sealed record EmailConfirmationRequestedEvent(
    Guid UserId,
    string Email,
    string UserName,
    [property: OutboxEncrypted] string ConfirmationToken,
    string BaseUrl);
