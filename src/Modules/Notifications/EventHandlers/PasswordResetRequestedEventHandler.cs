using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Modules.Notifications.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler
[InboxHandlerKey("notifications.password-reset-requested.handler")]
public sealed partial class PasswordResetRequestedEventHandler(
    IEmailSender emailSender,
    ILogger<PasswordResetRequestedEventHandler> logger) : IEventHandler<PasswordResetRequestedEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Password reset request";

    private const string TemplateText =
        "Hello {UserName},\n\n" +
        "We received a request to reset the password for your account.\n" +
        "Click the link below to set a new password:\n" +
        "{ResetLink}\n\n" +
        "This link will expire shortly. If you did not request a password reset,\n" +
        "you can safely ignore this email — your password will not be changed.";

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending password reset email to {Email} for user {UserName}")]
    private static partial void LogSendingPasswordReset(ILogger logger, string email, string userName);

    public async Task HandleAsync(PasswordResetRequestedEvent domainEvent, CancellationToken ct)
    {
        var resetLink =
            $"{domainEvent.BaseUrl}/auth/reset-password" +
            $"?email={Uri.EscapeDataString(domainEvent.Email)}" +
            $"&token={Uri.EscapeDataString(domainEvent.ResetToken)}";

        var body = TemplateText
            .Replace("{UserName}", domainEvent.UserName, StringComparison.Ordinal)
            .Replace("{ResetLink}", resetLink, StringComparison.Ordinal);

        LogSendingPasswordReset(logger, domainEvent.Email, domainEvent.UserName);

        await emailSender.SendAsync(domainEvent.Email, Subject, body, ct);
    }
}
