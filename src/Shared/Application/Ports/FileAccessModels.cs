namespace ModularMonolith.Shared.Application.Ports;

/// <summary>Public status snapshot, independent of the Files module's domain types.</summary>
public enum FileAccessStatus
{
    Pending,
    Processing,
    Ready,
    Failed
}

/// <summary>
/// Owner-visible metadata only. ContentType is empty until content has been generated.
/// TemplateVersion is an opaque string. Internal storage locations and failure details are never exposed.
/// </summary>
public sealed record FileMetadata(
    Guid Id,
    string OwnerType,
    string OwnerId,
    string ContentType,
    long Size,
    string? Sha256,
    FileAccessStatus Status,
    string? TemplateKey,
    string? TemplateVersion,
    DateTime CreatedAt,
    DateTime UpdatedAt);
