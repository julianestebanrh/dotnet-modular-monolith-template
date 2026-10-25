namespace ModularMonolith.Modules.Notifications.Infrastructure;

public sealed class SmtpSettings
{
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 587;
    public string FromEmail { get; init; } = string.Empty;
    public string FromName { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public bool EnableSsl { get; init; } = true;

    /// <summary>Maximum combined attachment bytes; larger deliveries use the owner download link.</summary>
    public long AttachmentMaxBytes { get; init; } = 5_242_880;

    /// <summary>
    /// Custom X- headers, for example X-SES-CONFIGURATION-SET for an Amazon SES configuration set.
    /// </summary>
    public Dictionary<string, string> Headers { get; init; } = [];
}
