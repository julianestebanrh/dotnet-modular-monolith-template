namespace ModularMonolith.Shared.Infrastructure.Storage;

/// <summary>Bound from Storage. No storage services are registered when Provider is absent.</summary>
public sealed class FileStorageOptions
{
    public string Provider { get; set; } = "";
    public string KeyPrefix { get; set; } = "";
    public long MaxFileSizeBytes { get; set; } = 26_214_400;
    public LocalStorageOptions Local { get; set; } = new();
    public S3StorageOptions S3 { get; set; } = new();
}

public sealed class LocalStorageOptions
{
    /// <summary>
    /// Required for Local. Relative paths resolve against AppContext.BaseDirectory, never the working
    /// directory. The root and its ancestors must be controlled by the host, not untrusted writers.
    /// Symlinks/reparse points at the root or beneath it are rejected; this is not an OS sandbox against
    /// hostile concurrent directory replacement. Use a dedicated root on a case-sensitive filesystem
    /// when distinct keys differing only by case must be supported.
    /// </summary>
    public string RootPath { get; set; } = "";
}

public sealed class S3StorageOptions
{
    /// <summary>Optional HTTP(S) endpoint. Omit for real AWS using Region.</summary>
    public string? ServiceUrl { get; set; }
    public string Region { get; set; } = "";
    public string Bucket { get; set; } = "";
    /// <summary>Configure credentials through secrets/configuration only; never log these options.</summary>
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    /// <summary>Defaults to true for a custom ServiceUrl, false for AWS.</summary>
    public bool? ForcePathStyle { get; set; }
    public string AuthenticationRegion { get; set; } = "us-east-1";
}
