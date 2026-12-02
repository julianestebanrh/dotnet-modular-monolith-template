using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MimeKit;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

internal sealed partial class SmtpSettingsValidator(IHostEnvironment? environment = null) : IValidateOptions<SmtpSettings>
{
    public const int MaxSendTimeoutSeconds = 120;

    internal const string HostError = "SmtpSettings:Host must be a valid SMTP host in Production.";
    [GeneratedRegex("\\AX-[A-Za-z0-9-]+\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderNamePattern();

    public ValidateOptionsResult Validate(string? name, SmtpSettings options)
    {
        var failures = new List<string>();
        if (environment?.IsProduction() == true)
        {
            if (string.IsNullOrWhiteSpace(options.Host) || Uri.CheckHostName(options.Host) == UriHostNameType.Unknown)
                failures.Add(HostError);

            if (!IsSenderAddress(options.FromEmail))
                failures.Add("SmtpSettings:FromEmail must be a single valid email address in Production.");

            if (options.Port is < 1 or > 65535)
                failures.Add("SmtpSettings:Port must be between 1 and 65535 in Production.");

            var noCredentials = string.IsNullOrEmpty(options.Username) && string.IsNullOrEmpty(options.Password);
            var pairedCredentials = !string.IsNullOrWhiteSpace(options.Username) && !string.IsNullOrWhiteSpace(options.Password);
            if (!noCredentials && !pairedCredentials)
                failures.Add("SmtpSettings:Username and SmtpSettings:Password must both be non-blank or both be empty in Production.");
        }

        if (options.SendTimeoutSeconds is < 1 or > MaxSendTimeoutSeconds)
            failures.Add($"SmtpSettings:SendTimeoutSeconds must be between 1 and {MaxSendTimeoutSeconds} (the Hangfire termination budget baseline).");

        if (options.AttachmentMaxBytes <= 0)
            failures.Add("SmtpSettings:AttachmentMaxBytes must be greater than zero.");

        foreach (var (key, value) in options.Headers)
        {
            if (!HeaderNamePattern().IsMatch(key))
                failures.Add("SmtpSettings:Headers names must use X- followed by letters, digits or hyphens.");

            if (string.IsNullOrEmpty(value) || value.Length > 998 || value.Any(char.IsControl))
                failures.Add("SmtpSettings:Headers values must be non-empty, at most 998 characters and contain no control characters.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsSenderAddress(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ||
            !MailboxAddress.TryParse(value, out var address) || address.Address != value)
            return false;

        var at = value.LastIndexOf('@');
        return at > 0 && Uri.CheckHostName(value[(at + 1)..]) != UriHostNameType.Unknown;
    }
}
