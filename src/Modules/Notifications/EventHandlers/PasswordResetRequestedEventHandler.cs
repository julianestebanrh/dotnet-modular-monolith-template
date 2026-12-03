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
    IEmailComposer emailComposer,
    ILogger<PasswordResetRequestedEventHandler> logger) : IEventHandler<PasswordResetRequestedEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Password reset request";

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending password reset email for user {UserId}")]
    private static partial void LogSendingPasswordReset(ILogger logger, Guid userId);

    public async Task HandleAsync(PasswordResetRequestedEvent domainEvent, CancellationToken ct)
    {
        var resetLink =
            $"{domainEvent.BaseUrl}/auth/reset-password" +
            $"?email={Uri.EscapeDataString(domainEvent.Email)}" +
            $"&token={Uri.EscapeDataString(domainEvent.ResetToken)}";

        var message = emailComposer.Compose("password-reset", domainEvent.Email, Subject,
            new PasswordResetModel(domainEvent.UserName, resetLink));

        LogSendingPasswordReset(logger, domainEvent.UserId);

        await emailSender.SendAsync(message, ct);
    }
}
