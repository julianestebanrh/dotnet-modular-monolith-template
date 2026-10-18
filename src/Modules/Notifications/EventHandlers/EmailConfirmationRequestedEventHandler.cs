using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Modules.Notifications.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler
[InboxHandlerKey("notifications.email-confirmation-requested.handler")]
public sealed partial class EmailConfirmationRequestedEventHandler(
    IEmailSender emailSender,
    IEmailComposer emailComposer,
    ILogger<EmailConfirmationRequestedEventHandler> logger) : IEventHandler<EmailConfirmationRequestedEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Confirm your email address";

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending email confirmation for user {UserId}")]
    private static partial void LogSendingEmailConfirmation(ILogger logger, Guid userId);

    public async Task HandleAsync(EmailConfirmationRequestedEvent domainEvent, CancellationToken ct)
    {
        var confirmationLink =
            $"{domainEvent.BaseUrl}/auth/confirm-email" +
            $"?email={Uri.EscapeDataString(domainEvent.Email)}" +
            $"&token={Uri.EscapeDataString(domainEvent.ConfirmationToken)}";

        var message = emailComposer.Compose("email-confirmation", domainEvent.Email, Subject,
            new EmailConfirmationModel(domainEvent.UserName, confirmationLink));

        LogSendingEmailConfirmation(logger, domainEvent.UserId);

        await emailSender.SendAsync(message, ct);
    }
}
