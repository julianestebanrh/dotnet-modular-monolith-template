using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

/// <summary>
/// Sends composed MIME messages using MailKit's SMTP client.
/// </summary>
internal sealed partial class SmtpMimeMessageTransport(
    IOptions<SmtpSettings> options,
    ILogger<SmtpMimeMessageTransport> logger,
    IHostEnvironment? environment = null) : IMimeMessageTransport
{
    private readonly SmtpSettings _settings = options.Value;

    // Addresses and subjects are user data (a document title can be a subject); log only the recipient count.
    [LoggerMessage(Level = LogLevel.Warning, Message = "SmtpSettings.Host is not configured — skipping email send to {RecipientCount} recipient(s)")]
    private static partial void LogSkippedSend(ILogger logger, int recipientCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sent to {RecipientCount} recipient(s)")]
    private static partial void LogEmailSent(ILogger logger, int recipientCount);

    public async Task SendAsync(MimeMessage message, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.Host))
        {
            // Also fail closed when a caller supplies Options.Create and bypasses startup validation.
            if (environment?.IsProduction() == true)
                throw new InvalidOperationException(SmtpSettingsValidator.HostError);

            if (logger.IsEnabled(LogLevel.Warning))
                LogSkippedSend(logger, message.To.Count);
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
            LogEmailSent(logger, message.To.Count);
    }
}
