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
    ILogger<UserRegisteredEventHandler> logger) : IEventHandler<UserRegisteredEvent>
#pragma warning restore CA1711
{
    private const string Subject = "Welcome! Please confirm your email";

    private const string TemplateText =
        "Welcome to {AppName}, {UserName}!\n\n" +
        "Please confirm your email address by clicking the link below:\n" +
        "{ConfirmationLink}\n\n" +
        "If you did not create this account, you can safely ignore this email.";

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending welcome email to {Email} for user {UserName}")]
    private static partial void LogSendingWelcomeEmail(ILogger logger, string email, string userName);

    public async Task HandleAsync(UserRegisteredEvent domainEvent, CancellationToken ct)
    {
        var confirmationLink =
            $"{domainEvent.BaseUrl}/auth/confirm-email" +
            $"?email={Uri.EscapeDataString(domainEvent.Email)}" +
            $"&token={Uri.EscapeDataString(domainEvent.Token)}";

        var body = TemplateText
            .Replace("{AppName}", "ModularMonolith", StringComparison.Ordinal)
            .Replace("{UserName}", domainEvent.UserName, StringComparison.Ordinal)
            .Replace("{ConfirmationLink}", confirmationLink, StringComparison.Ordinal);

        LogSendingWelcomeEmail(logger, domainEvent.Email, domainEvent.UserName);

        await emailSender.SendAsync(domainEvent.Email, Subject, body, ct);
    }
}
