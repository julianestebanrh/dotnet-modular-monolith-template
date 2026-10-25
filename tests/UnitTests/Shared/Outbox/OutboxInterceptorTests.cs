using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.UnitTests.Shared.Outbox;

public sealed class OutboxInterceptorTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task SavingChanges_ProtectsExplicitAndDomainMessages_AccordingToFlag(string? flag, bool encrypted)
    {
        var services = new ServiceCollection();
        var settings = new Dictionary<string, string?>();
        if (flag is not null)
            settings["Outbox:EncryptSensitiveFields"] = flag;
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddOutboxProcessor();
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        using var provider = services.BuildServiceProvider();
        var interceptor = provider.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>();
        var options = new DbContextOptionsBuilder<TestContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=test;Password=test").Options;
        await using var db = new TestContext(options);
        var @event = new UserRegisteredEvent(Guid.NewGuid(), "user@example.com", "User", "explicit-token", "https://example.com");
        var explicitMessage = OutboxMessage.Create(@event, DateTime.UtcNow);
        var unmarkedMessage = OutboxMessage.Create("unmarked-event", DateTime.UtcNow);
        db.AddRange(explicitMessage, unmarkedMessage);
        var aggregate = new TestAggregate();
        db.Add(aggregate);
        var eventData = new DbContextEventData(null!, (_, _) => string.Empty, db);

        await interceptor.SavingChangesAsync(eventData, default);

        var messages = db.ChangeTracker.Entries<OutboxMessage>().Select(entry => entry.Entity).ToList();
        messages.Should().HaveCount(3);
        aggregate.DomainEvents.Should().BeEmpty();
        unmarkedMessage.Content.Should().Be("\"unmarked-event\"");
        var explicitValue = JsonSerializer.Deserialize<UserRegisteredEvent>(explicitMessage.Content)!.Token;
        var domainMessage = messages.Single(message => message.Type == typeof(TestCredentialEvent).AssemblyQualifiedName);
        var domainValue = JsonSerializer.Deserialize<TestCredentialEvent>(domainMessage.Content)!.Token;
        if (encrypted)
        {
            explicitValue.Should().StartWith("enc:v1:").And.NotContain("explicit-token");
            domainValue.Should().StartWith("enc:v1:").And.NotContain("domain-token");
        }
        else
        {
            explicitValue.Should().Be("explicit-token");
            domainValue.Should().Be("domain-token");
        }
        var savedContent = explicitMessage.Content;
        await interceptor.SavingChangesAsync(eventData, default);
        explicitMessage.Content.Should().Be(savedContent);
        db.ChangeTracker.Entries<OutboxMessage>().Should().HaveCount(3);
    }

    private sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OutboxMessage>();
            modelBuilder.Entity<TestAggregate>().Ignore(entity => entity.DomainEvents);
        }
    }

    private sealed class TestAggregate : Entity<Guid>
    {
        public TestAggregate() : base(Guid.NewGuid()) => RaiseDomainEvent(new TestCredentialEvent("domain-token"));
    }

    public sealed record TestCredentialEvent([property: OutboxEncrypted] string Token) : IDomainEvent;
}
