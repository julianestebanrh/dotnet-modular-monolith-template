namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// A storage failure containing only a safe provider name and a fixed reason, never a key, absolute
/// path, content, credential, presigned URL or original provider exception.
/// </summary>
public sealed class FileStorageException : Exception
{
    public FileStorageException(FileStorageFailure failure, bool s3Compatible)
        : base($"{(s3Compatible ? "S3Compatible" : "Local")} file storage {Reason(failure)}.")
    {
        Failure = failure;
    }

    public FileStorageFailure Failure { get; }

    private static string Reason(FileStorageFailure failure) => failure switch
    {
        FileStorageFailure.InvalidKey => "key is invalid",
        FileStorageFailure.SizeLimitExceeded => "size limit exceeded",
        FileStorageFailure.InvalidLifetime => "URL lifetime is invalid",
        _ => "operation failed"
    };
}

/// <summary>Safe, provider-independent categories for callers to handle without parsing messages.</summary>
public enum FileStorageFailure
{
    ProviderFailure,
    InvalidKey,
    SizeLimitExceeded,
    InvalidLifetime
}
