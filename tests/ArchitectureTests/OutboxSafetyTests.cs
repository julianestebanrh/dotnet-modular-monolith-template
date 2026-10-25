using System.Reflection;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.ArchitectureTests;

public sealed class OutboxSafetyTests
{
    private static readonly string[] CredentialFragments = ["Token", "Secret", "Password"];
    [Fact]
    public void ContractEventProperties_WithCredentialNames_MustCarryOutboxEncryptedAttribute()
    {
        var violations = typeof(UserRegisteredEvent).Assembly.GetTypes()
            .Where(type => type.Namespace == "ModularMonolith.Shared.Contracts.Events")
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => CredentialFragments.Any(fragment =>
                    property.Name.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
                .Where(property => property.GetCustomAttribute<OutboxEncryptedAttribute>() is null)
                .Select(property => $"{type.FullName}.{property.Name}"))
            .ToList();

        violations.Should().BeEmpty("credential-shaped Contracts event properties must carry " +
            "[property: OutboxEncrypted] so credentials cannot be persisted in plaintext");
    }
}
