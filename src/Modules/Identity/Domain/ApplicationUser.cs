using Microsoft.AspNetCore.Identity;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Identity.Domain;

public sealed class ApplicationUser : IdentityUser<Guid>, IAuditable
{
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    /// <summary>
    /// Set by <see cref="Anonymize"/> when the user's PII is overwritten. Null while the
    /// account is live. Preserves FK rows in audit_logs / refresh_tokens / outbox
    /// without exposing the original identity.
    /// </summary>
    public DateTime? AnonymizedAt { get; private set; }

    // Required by EF Core for materialization
    private ApplicationUser() { }

    public static ApplicationUser Create(string email, string userName, DateTime utcNow)
    {
        return new ApplicationUser
        {
            Id = Guid.NewGuid(),
            Email = email,
            UserName = userName,
            CreatedAt = utcNow
        };
    }

    /// <summary>
    /// Overwrites PII fields with non-identifying placeholders derived from the user's Id
    /// and stamps <see cref="AnonymizedAt"/>. Idempotent — calling on an already-anonymized
    /// account leaves the previous values intact (no error). No FK cascade — referential
    /// integrity is preserved so audit/refresh-token rows survive.
    /// </summary>
    public void Anonymize(DateTime utcNow)
    {
        if (AnonymizedAt.HasValue)
            return;

        var placeholder = $"deleted-{Id}";
        var placeholderEmail = $"{placeholder}@anonymized.local";

        Email = placeholderEmail;
        NormalizedEmail = placeholderEmail.ToUpperInvariant();
        UserName = placeholder;
        NormalizedUserName = placeholder.ToUpperInvariant();
        PhoneNumber = null;

        AnonymizedAt = utcNow;
    }
}
