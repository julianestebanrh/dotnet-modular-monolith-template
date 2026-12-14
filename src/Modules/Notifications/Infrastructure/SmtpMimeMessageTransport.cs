using MailKit;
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

        var timeout = TimeSpan.FromSeconds(_settings.SendTimeoutSeconds);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);

        // MailKit's Timeout bounds each network operation; the linked deadline bounds the whole delivery.
        using var client = new SmtpClient { Timeout = (int)timeout.TotalMilliseconds };

        var secureOptions = _settings.EnableSsl
            ? SecureSocketOptions.StartTls
            : SecureSocketOptions.None;

        try
        {
            await client.ConnectAsync(_settings.Host, _settings.Port, secureOptions, deadline.Token);

            if (!string.IsNullOrEmpty(_settings.Username))
                await client.AuthenticateAsync(_settings.Username, _settings.Password, deadline.Token);

            await client.SendAsync(message, deadline.Token);
            await client.DisconnectAsync(quit: true, deadline.Token);
        }
        catch (Exception ex) when ((ex is OperationCanceledException && !ct.IsCancellationRequested) || ex is TimeoutException)
        {
            // The overall deadline cancels the token; MailKit's per-operation timeout has the same duration and
            // reports a TimeoutException of its own when it fires first. Either way the delivery exceeded the
            // configured bound, so both surface as one exception. It is an ordinary delivery failure: the
            // Outbox records it and retries with backoff.
            throw new TimeoutException(
                $"SMTP delivery exceeded SmtpSettings:SendTimeoutSeconds ({_settings.SendTimeoutSeconds} s).", ex);
        }

        if (logger.IsEnabled(LogLevel.Information))
            LogEmailSent(logger, message.To.Count);
    }
}
