using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Application;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

/// <summary>
/// MailKit-backed implementation of <see cref="IEmailSender"/>.
/// Plain-text body only — Notifications module keeps emails simple and dependency-free of HTML templating libs.
/// </summary>
public sealed partial class SmtpEmailSender(
    IOptions<SmtpSettings> options,
    ILogger<SmtpEmailSender> logger) : IEmailSender
{
    private readonly SmtpSettings _settings = options.Value;

    [LoggerMessage(Level = LogLevel.Warning, Message = "SmtpSettings.Host is not configured — skipping email send to {To}")]
    private static partial void LogSkippedSend(ILogger logger, string to);

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sent to {To} with subject '{Subject}'")]
    private static partial void LogEmailSent(ILogger logger, string to, string subject);

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_settings.Host))
        {
            LogSkippedSend(logger, to);
            return;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(_settings.FromName, _settings.FromEmail));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        using var client = new SmtpClient();

        var secureOptions = _settings.EnableSsl
            ? SecureSocketOptions.StartTls
            : SecureSocketOptions.None;

        await client.ConnectAsync(_settings.Host, _settings.Port, secureOptions, ct);

        if (!string.IsNullOrEmpty(_settings.Username))
            await client.AuthenticateAsync(_settings.Username, _settings.Password, ct);

        await client.SendAsync(message, ct);
        await client.DisconnectAsync(quit: true, ct);

        LogEmailSent(logger, to, subject);
    }
}
