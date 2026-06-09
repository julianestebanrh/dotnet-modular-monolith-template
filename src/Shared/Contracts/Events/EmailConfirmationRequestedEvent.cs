namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by RegisterCommandHandler alongside UserRegisteredEvent.
/// Consumed by Notifications module to send email confirmation link.
/// </summary>
public sealed record EmailConfirmationRequestedEvent(
    Guid UserId,
    string Email,
    string UserName,
    string ConfirmationToken,
    string BaseUrl);
