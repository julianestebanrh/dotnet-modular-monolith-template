using ErrorOr;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Certificates.Domain;

public sealed class Certificate : Entity<Guid>, IAuditable, IUserOwned
{
    public Guid UserId { get; private set; }
    public string RecipientName { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string RequesterEmail { get; private set; } = string.Empty;
    public CertificateStatus Status { get; private set; }
    public Guid? FileId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    private Certificate() { }

    // Email is a snapshot supplied by the application from ICurrentUser, never caller-selected ownership.
    public static ErrorOr<Certificate> Request(Guid userId, string recipientName, string title, string requesterEmail)
    {
        if (userId == Guid.Empty || !IsRequired(recipientName, 200) ||
            !IsRequired(title, 200) || !IsRequired(requesterEmail, 320))
            return Error.Validation("Certificates.InvalidRequest",
                "An owner, recipient name and title (maximum 200 characters each), and requester email (maximum 320 characters) are required.");

        return new Certificate
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            RecipientName = recipientName,
            Title = title,
            RequesterEmail = requesterEmail,
            Status = CertificateStatus.Requested
        };
    }

    public ErrorOr<Success> MarkReady(Guid fileId, DateTime utcNow)
    {
        if (Status != CertificateStatus.Requested) return InvalidTransition();
        if (fileId == Guid.Empty)
            return Error.Validation("Certificates.InvalidFile", "A file identifier is required.");

        FileId = fileId;
        Status = CertificateStatus.Ready;
        UpdatedAt = utcNow;
        return Result.Success;
    }

    public ErrorOr<Success> MarkFailed(DateTime utcNow)
    {
        if (Status != CertificateStatus.Requested) return InvalidTransition();

        Status = CertificateStatus.Failed;
        UpdatedAt = utcNow;
        return Result.Success;
    }

    private static bool IsRequired(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum;

    private static Error InvalidTransition() =>
        Error.Conflict("Certificates.InvalidTransition", "The certificate cannot perform this transition in its current state.");
}
