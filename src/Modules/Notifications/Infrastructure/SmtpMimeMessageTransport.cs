using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

/// <summary>
/// Sends composed MIME messages using MailKit's SMTP client.
/// </summary>
internal sealed partial class SmtpMimeMessageTransport(
    IOptions<SmtpSettings> options,
    ILogger<SmtpMimeMessageTransport> logger) : IMimeMessageTransport
{
    private readonly SmtpSettings _settings = options.Value;

    [LoggerMessage(Level = LogLevel.Warning, Message = "SmtpSettings.Host is not configured — skipping email send to {To}")]
    private static partial void LogSkippedSend(ILogger logger, InternetAddressList to);

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sent to {To} with subject '{Subject}'")]
    private static partial void LogEmailSent(ILogger logger, InternetAddressList to, string? subject);

    public async Task SendAsync(MimeMessage message, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_settings.Host))
        {
            if (logger.IsEnabled(LogLevel.Warning))
                LogSkippedSend(logger, message.To);
            return;
        }

        using var client = new SmtpClient();

        var secureOptions = _settings.EnableSsl
            ? SecureSocketOptions.StartTls
            : SecureSocketOptions.None;

        await client.ConnectAsync(_settings.Host, _settings.Port, secureOptions, ct);

        if (!string.IsNullOrEmpty(_settings.Username))
            await client.AuthenticateAsync(_settings.Username, _settings.Password, ct);

        await client.SendAsync(message, ct);
        await client.DisconnectAsync(quit: true, ct);

        if (logger.IsEnabled(LogLevel.Information))
            LogEmailSent(logger, message.To, message.Subject);
    }
}
