using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

internal sealed partial class SmtpSettingsValidator : IValidateOptions<SmtpSettings>
{
    [GeneratedRegex("\\AX-[A-Za-z0-9-]+\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderNamePattern();

    public ValidateOptionsResult Validate(string? name, SmtpSettings options)
    {
        var failures = new List<string>();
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
}
