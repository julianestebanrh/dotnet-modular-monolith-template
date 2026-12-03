using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.UnitTests.Shared.Outbox;

public sealed class OutboxPayloadProtectorTests
{
    private const string Token = "raw-token+/=\"\\\n";
    private readonly OutboxPayloadProtector _protector = new(new EphemeralDataProtectionProvider());

    public static TheoryData<object, string> CredentialEvents => new()
    {
        { new UserRegisteredEvent(Guid.NewGuid(), "user@example.com", "User", Token, "https://example.com"), "Token" },
        { new EmailConfirmationRequestedEvent(Guid.NewGuid(), "user@example.com", "User", Token, "https://example.com"), "ConfirmationToken" },
        { new PasswordResetRequestedEvent(Guid.NewGuid(), "user@example.com", "User", Token, "https://example.com"), "ResetToken" }
    };

    [Theory]
    [MemberData(nameof(CredentialEvents))]
    public void Protect_RoundTripsOnlyMarkedFields_AsValidJson(object @event, string field)
    {
        var type = @event.GetType();
        var alias = type.GetCustomAttribute<EventTypeNameAttribute>()!.Name;
        var json = JsonSerializer.Serialize(@event, type);

        var encrypted = _protector.Protect(alias, json);
        var document = JsonNode.Parse(encrypted)!.AsObject();
        document[field]!.GetValue<string>().Should().StartWith("enc:v1:").And.NotContain(Token);
        foreach (var property in JsonNode.Parse(json)!.AsObject().Where(property => property.Key != field))
            JsonNode.DeepEquals(document[property.Key], property.Value).Should().BeTrue();
        JsonNode.DeepEquals(JsonNode.Parse(_protector.Unprotect(alias, encrypted)), JsonNode.Parse(json))
            .Should().BeTrue();
        _protector.Protect(alias, encrypted).Should().Be(encrypted, "saving again must not double-encrypt");
        _protector.Protect(type.AssemblyQualifiedName!, json).Should().Contain("enc:v1:", "legacy CLR names resolve too");
    }

    [Theory]
    [MemberData(nameof(CredentialEvents))]
    public void Unprotect_LegacyJson_IsByteUnchanged(object @event, string field)
    {
        var json = JsonSerializer.Serialize(@event, @event.GetType());
        json.Should().Contain(field);
        _protector.Unprotect(@event.GetType().AssemblyQualifiedName!, json).Should().Be(json);
    }

    [Theory]
    [MemberData(nameof(CredentialEvents))]
    public void Redact_ReplacesOnlyCredentialFields_EncryptedOrPlain(object @event, string field)
    {
        var typeName = @event.GetType().AssemblyQualifiedName!;
        var json = JsonSerializer.Serialize(@event, @event.GetType());
        var expected = JsonNode.Parse(json)!;
        expected[field] = "[redacted]";

        foreach (var input in new[] { json, _protector.Protect(typeName, json) })
        {
            var redacted = _protector.Redact(typeName, input);
            JsonNode.DeepEquals(JsonNode.Parse(redacted), expected).Should().BeTrue();
            _protector.Redact(typeName, redacted).Should().Be(redacted);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unprotect_WrongKeyOrTamperedValue_ThrowsWithoutPayload(bool tamper)
    {
        var @event = new UserRegisteredEvent(Guid.NewGuid(), "user@example.com", "User", Token, "https://example.com");
        var json = JsonSerializer.Serialize(@event);
        var encrypted = _protector.Protect("identity.user-registered", json);
        var reader = new OutboxPayloadProtector(new EphemeralDataProtectionProvider());
        if (tamper)
        {
            var document = JsonNode.Parse(encrypted)!;
            document["Token"] = "enc:v1:tampered-credential-value";
            encrypted = document.ToJsonString();
            reader = _protector;
        }

        var act = () => reader.Unprotect("identity.user-registered", encrypted);

        var exception = act.Should().Throw<CryptographicException>().Which;
        exception.Message.Should().Be("Unable to unprotect outbox event fields.");
        exception.InnerException.Should().BeNull();
        exception.ToString().Should().NotContain(Token).And.NotContain(@event.Email)
            .And.NotContain("tampered-credential-value");
    }

    [Fact]
    public void UnmarkedAndUnknownTypes_AreByteUnchanged()
    {
        const string json = "{ \"Email\": \"enc:v1:not-a-credential\", \"Nested\": { \"Token\": \"plain\" } }";
        foreach (var typeName in new[] { typeof(string).AssemblyQualifiedName!, "unknown-event" })
        {
            _protector.Protect(typeName, json).Should().Be(json);
            _protector.Unprotect(typeName, json).Should().Be(json);
            _protector.Redact(typeName, json).Should().Be(json);
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Token\":null}")]
    public void MissingOrNullCredential_IsUnchanged(string json)
    {
        _protector.Protect("identity.user-registered", json).Should().Be(json);
        _protector.Unprotect("identity.user-registered", json).Should().Be(json);
        _protector.Redact("identity.user-registered", json).Should().Be(json);
    }
}
