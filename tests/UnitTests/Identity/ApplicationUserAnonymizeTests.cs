using FluentAssertions;
using ModularMonolith.Modules.Identity.Domain;

namespace ModularMonolith.UnitTests.Identity;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-01: Anonymize-on-delete preserves FK rows
/// by overwriting PII fields with non-identifying values. AnonymizedAt is set,
/// and the operation is idempotent (calling twice does not error and leaves the
/// account in the anonymized state).
/// </summary>
public sealed class ApplicationUserAnonymizeTests
{
    private static ApplicationUser CreateUser(string email = "alice@example.com", string userName = "alice")
    {
        var fixedUtcNow = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var user = ApplicationUser.Create(email, userName, fixedUtcNow);
        user.PhoneNumber = "+15555550100";
        return user;
    }

    [Fact]
    public void Anonymize_OverwritesPiiFields()
    {
        var user = CreateUser();

        user.Anonymize(new DateTime(2026, 1, 20, 12, 0, 0, DateTimeKind.Utc));

        user.Email.Should().Be($"deleted-{user.Id}@anonymized.local");
        user.UserName.Should().Be($"deleted-{user.Id}");
        user.NormalizedEmail.Should().Be(user.Email!.ToUpperInvariant());
        user.NormalizedUserName.Should().Be(user.UserName!.ToUpperInvariant());
        user.PhoneNumber.Should().BeNull();
    }

    [Fact]
    public void Anonymize_SetsAnonymizedAtToProvidedUtcNow()
    {
        var user = CreateUser();
        var anonymizedAt = new DateTime(2026, 2, 1, 8, 30, 0, DateTimeKind.Utc);

        user.Anonymize(anonymizedAt);

        user.AnonymizedAt.Should().Be(anonymizedAt);
    }

    [Fact]
    public void Anonymize_IsIdempotentOnSecondCall()
    {
        var user = CreateUser();
        var firstUtcNow = new DateTime(2026, 1, 20, 12, 0, 0, DateTimeKind.Utc);
        var secondUtcNow = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        user.Anonymize(firstUtcNow);
        var emailAfterFirst = user.Email;
        var anonymizedAtAfterFirst = user.AnonymizedAt;

        var act = () => user.Anonymize(secondUtcNow);

        act.Should().NotThrow();
        user.Email.Should().Be(emailAfterFirst);
        user.AnonymizedAt.Should().Be(anonymizedAtAfterFirst);
    }
}