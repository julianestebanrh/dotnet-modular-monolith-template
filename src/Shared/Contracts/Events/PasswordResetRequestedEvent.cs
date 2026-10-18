using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by ForgotPasswordCommandHandler.
/// Consumed by Notifications module to send password reset email.
/// ALWAYS raised regardless of whether the email exists (anti-enumeration).
/// </summary>
[EventTypeName("identity.password-reset-requested")]
public sealed record PasswordResetRequestedEvent(
    Guid UserId,
    string Email,
    string UserName,
    [property: OutboxEncrypted] string ResetToken,
    string BaseUrl);
