using Microsoft.Extensions.Options;

namespace ModularMonolith.Shared.Infrastructure.Storage;

internal sealed class FileStorageOptionsValidator : IValidateOptions<FileStorageOptions>
{
    public ValidateOptionsResult Validate(string? name, FileStorageOptions options)
    {
        var failures = new List<string>();
        if (options.Provider is not ("Local" or "S3Compatible"))
            failures.Add("Storage:Provider must be Local or S3Compatible.");
        if (options.MaxFileSizeBytes <= 0)
            failures.Add("Storage:MaxFileSizeBytes must be greater than zero.");
        if (options.KeyPrefix is null || (options.KeyPrefix.Length > 0 && !StorageKey.IsValid(options.KeyPrefix)))
            failures.Add("Storage:KeyPrefix must be an empty or valid relative storage key without leading/trailing slash.");
        if (options.Provider == "Local")
        {
            if (string.IsNullOrWhiteSpace(options.Local.RootPath))
                failures.Add("Storage:Local:RootPath is required for Local.");
            else
            {
                try { _ = Path.GetFullPath(options.Local.RootPath, AppContext.BaseDirectory); }
                catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
                { failures.Add("Storage:Local:RootPath must be a valid path."); }
            }
        }
        if (options.Provider == "S3Compatible")
        {
            var s3 = options.S3;
            if (string.IsNullOrWhiteSpace(s3.Bucket)) failures.Add("Storage:S3:Bucket is required.");
            if (string.IsNullOrWhiteSpace(s3.Region)) failures.Add("Storage:S3:Region is required.");
            if (string.IsNullOrWhiteSpace(s3.AccessKey) || string.IsNullOrWhiteSpace(s3.SecretKey))
                failures.Add("Storage:S3 credentials must be configured.");
            if (string.IsNullOrWhiteSpace(s3.AuthenticationRegion)) failures.Add("Storage:S3:AuthenticationRegion is required.");
            if (s3.ServiceUrl is not null && (!Uri.TryCreate(s3.ServiceUrl, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0
                || uri.Query.Length != 0 || uri.Fragment.Length != 0))
                failures.Add("Storage:S3:ServiceUrl must be an absolute HTTP(S) URL without credentials, query or fragment.");
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
