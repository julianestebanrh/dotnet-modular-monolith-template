using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pipeline;

namespace ModularMonolith.UnitTests.Shared;

// Declared at namespace scope so Castle DynamicProxy / reflection can access the type.
internal sealed record RedactorTestCommand(
    string PublicValue,
    [property: SensitiveData] string SecretValue,
    [property: SensitiveData] string Token) : ICommand<string>;

internal sealed record RedactorNestedCommand(
    string Name,
    [property: SensitiveData] string Password,
    RedactorInnerObject Inner) : ICommand<string>;

internal sealed record RedactorInnerObject(
    [property: SensitiveData] string InnerSecret,
    string InnerPublic);

public sealed class SensitiveDataRedactorTests
{
    [Fact]
    public void Redact_OnCommandWithSensitiveProperty_ReplacesValueWithRedactedPlaceholder()
    {
        // Arrange
        var command = new RedactorTestCommand("public", "plaintext-pwd", "plaintext-token");

        // Act
        var result = SensitiveDataRedactor.Redact(command);

        // Assert
        result.Should().ContainKey("SecretValue");
        result["SecretValue"].Should().Be("***REDACTED***");
    }

    [Fact]
    public void Redact_OnCommandWithSensitiveProperty_PreservesNonSensitiveValues()
    {
        // Arrange
        var command = new RedactorTestCommand("public", "plaintext-pwd", "plaintext-token");

        // Act
        var result = SensitiveDataRedactor.Redact(command);

        // Assert
        result.Should().ContainKey("PublicValue");
        result["PublicValue"].Should().Be("public");
    }

    [Fact]
    public void Redact_OnCommandWithMultipleSensitiveProperties_RedactsAll()
    {
        // Arrange
        var command = new RedactorTestCommand("public", "plaintext-pwd", "plaintext-token");

        // Act
        var result = SensitiveDataRedactor.Redact(command);

        // Assert
        result.Should().HaveCount(3);
        result["SecretValue"].Should().Be("***REDACTED***");
        result["Token"].Should().Be("***REDACTED***");
    }

    [Fact]
    public void Redact_OnCommandWithoutSensitiveProperties_PreservesAllValues()
    {
        // Arrange — record with no [SensitiveData] attribute
        var command = new RedactorNonSensitiveCommand("alpha", "beta", 42);

        // Act
        var result = SensitiveDataRedactor.Redact(command);

        // Assert
        result.Should().HaveCount(3);
        result["Name"].Should().Be("alpha");
        result["Description"].Should().Be("beta");
        result["Count"].Should().Be(42);
    }

    [Fact]
    public void Redact_NeverIncludesPlaintextForMarkedProperty()
    {
        // Arrange — explicit guard test: marked properties MUST NOT appear in plain form
        const string plaintext = "SuperSecretP@ssw0rd!";
        var command = new RedactorTestCommand("public", plaintext, "token");

        // Act
        var result = SensitiveDataRedactor.Redact(command);

        // Assert — every serialized value scanned; the plaintext MUST NOT surface anywhere
        var allValues = result.Values.Select(v => v?.ToString() ?? string.Empty).ToList();
        allValues.Should().NotContain(plaintext);
    }
}

internal sealed record RedactorNonSensitiveCommand(
    string Name,
    string Description,
    int Count) : ICommand<string>;
