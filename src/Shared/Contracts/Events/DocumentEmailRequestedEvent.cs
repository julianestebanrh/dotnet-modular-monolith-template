using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>Raised through the owner's Outbox after authorizing document delivery; consumed by Notifications.</summary>
[EventTypeName("notifications.document-email-requested")]
public sealed record DocumentEmailRequestedEvent(
    string OwnerModule,
    string ToEmail,
    string RecipientName,
    string Subject,
    string Message,
    IReadOnlyList<EmailFileReference> Files,
    string DownloadUrl);

[EventTypeName("notifications.email-file-reference")]
public sealed record EmailFileReference(Guid FileId, string FileName);
