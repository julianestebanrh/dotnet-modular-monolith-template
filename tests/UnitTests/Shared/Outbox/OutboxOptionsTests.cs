using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox;
using Microsoft.AspNetCore.DataProtection;
using System.Reflection;

namespace ModularMonolith.UnitTests.Shared.Outbox;

public sealed class OutboxOptionsTests
{
    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 40)]
    [InlineData(7, 640)]
    [InlineData(8, 900)]
    [InlineData(50, 900)]
    public void RetryDelay_DoublesFromTheBase_UpToTheCap(int attempt, int expectedSeconds)
    {
        var options = new OutboxOptions();

        options.RetryDelay(attempt).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public void Defaults_SurviveATransientOutageOfAboutFiftyMinutes()
    {
        var options = new OutboxOptions();

        var totalBackoff = Enumerable.Range(1, options.MaxRetries - 1).Sum(attempt => options.RetryDelay(attempt).TotalSeconds);

        totalBackoff.Should().BeGreaterThan(TimeSpan.FromMinutes(45).TotalSeconds,
            "a short SMTP or downstream outage must not dead-letter messages");
    }

    [Fact]
    public void RetryDelay_IsZero_WhenTheBaseIsZero()
    {
        new OutboxOptions { RetryBaseDelaySeconds = 0 }.RetryDelay(5).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void HasEncryptedFields_IdentifiesCredentialEvents()
    {
        var protector = new OutboxPayloadProtector(new EphemeralDataProtectionProvider());

        protector.HasEncryptedFields(Alias<PasswordResetRequestedEvent>()).Should().BeTrue();
        protector.HasEncryptedFields(Alias<PlainEvent>()).Should().BeFalse();
        protector.HasEncryptedFields("unknown.event").Should().BeFalse();
    }

    [EventTypeName("tests.outbox.options-plain")]
    public sealed record PlainEvent(Guid Id);

    private static string Alias<T>() => typeof(T).GetCustomAttribute<EventTypeNameAttribute>()!.Name;
}
