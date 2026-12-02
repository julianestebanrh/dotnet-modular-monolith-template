using Microsoft.Extensions.Options;

namespace ModularMonolith.Shared.Infrastructure.Pdf;

internal sealed class GotenbergOptionsValidator : IValidateOptions<GotenbergOptions>
{
    public ValidateOptionsResult Validate(string? name, GotenbergOptions options)
    {
        var failures = new List<string>();
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            failures.Add("Pdf:Gotenberg:BaseUrl must be an internal absolute HTTP(S) URL without credentials, query or fragment.");
        if (options.TimeoutSeconds is <= 0 or > 300)
            failures.Add("Pdf:Gotenberg:TimeoutSeconds must be between 1 and 300.");
        if (options.MaxRequestBytes <= 0)
            failures.Add("Pdf:Gotenberg:MaxRequestBytes must be greater than zero.");
        if (options.MaxPdfBytes <= 0)
            failures.Add("Pdf:Gotenberg:MaxPdfBytes must be greater than zero.");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
