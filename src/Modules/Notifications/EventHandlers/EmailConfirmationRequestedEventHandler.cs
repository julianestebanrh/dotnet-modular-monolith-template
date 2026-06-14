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
    ILogger<EmailConfirmationRequestedEventHandler> logger) : IEventHandler<EmailConfirmationRequestedEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Confirm your email address";

    private const string TemplateText =
        "Hello {UserName},\n\n" +
        "Please confirm your email address by clicking the link below:\n" +
        "{ConfirmationLink}\n\n" +
        "If you did not request this, you can safely ignore this email.";

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending email confirmation to {Email} for user {UserName}")]
    private static partial void LogSendingEmailConfirmation(ILogger logger, string email, string userName);

    public async Task HandleAsync(EmailConfirmationRequestedEvent domainEvent, CancellationToken ct)
    {
        var confirmationLink =
            $"{domainEvent.BaseUrl}/auth/confirm-email" +
            $"?email={Uri.EscapeDataString(domainEvent.Email)}" +
            $"&token={Uri.EscapeDataString(domainEvent.ConfirmationToken)}";

        var body = TemplateText
            .Replace("{UserName}", domainEvent.UserName, StringComparison.Ordinal)
            .Replace("{ConfirmationLink}", confirmationLink, StringComparison.Ordinal);

        LogSendingEmailConfirmation(logger, domainEvent.Email, domainEvent.UserName);

        await emailSender.SendAsync(domainEvent.Email, Subject, body, ct);
    }
}
