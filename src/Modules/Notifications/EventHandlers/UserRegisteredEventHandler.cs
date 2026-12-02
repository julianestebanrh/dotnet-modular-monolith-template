using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Modules.Notifications.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler
[InboxHandlerKey("notifications.user-registered.handler")]
public sealed partial class UserRegisteredEventHandler(
    IEmailSender emailSender,
    IEmailComposer emailComposer,
    ILogger<UserRegisteredEventHandler> logger) : IEventHandler<UserRegisteredEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Welcome! Please confirm your email";

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending welcome email for user {UserId}")]
    private static partial void LogSendingWelcomeEmail(ILogger logger, Guid userId);

    public async Task HandleAsync(UserRegisteredEvent domainEvent, CancellationToken ct)
    {
        var confirmationLink =
            $"{domainEvent.BaseUrl}/auth/confirm-email" +
            $"?email={Uri.EscapeDataString(domainEvent.Email)}" +
            $"&token={Uri.EscapeDataString(domainEvent.Token)}";

        var message = emailComposer.Compose("welcome", domainEvent.Email, Subject,
            new WelcomeEmailModel("ModularMonolith", domainEvent.UserName, confirmationLink));

        LogSendingWelcomeEmail(logger, domainEvent.UserId);

        await emailSender.SendAsync(message, ct);
    }
}
