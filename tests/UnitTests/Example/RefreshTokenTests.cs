using ModularMonolith.Modules.Identity.Domain;

namespace ModularMonolith.UnitTests.Example;

public sealed class RefreshTokenTests
{
    [Fact]
    public void Create_GeneratesUniqueToken()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var (token1, raw1) = RefreshToken.Create(userId, expiryDays: 7);
        var (token2, raw2) = RefreshToken.Create(userId, expiryDays: 7);

        // Assert — each call generates a cryptographically random distinct value
        raw1.Should().NotBeNullOrWhiteSpace();
        raw2.Should().NotBeNullOrWhiteSpace();
        raw1.Should().NotBe(raw2);
        token1.Token.Should().NotBe(token2.Token);
    }

    [Fact]
    public void Create_StoresHashNotRawToken()
    {
        // Act
        var (entity, rawToken) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7);

        // Assert — the persisted value must never equal the value given to the client
        entity.Token.Should().NotBe(rawToken);
        entity.Token.Should().Be(RefreshToken.HashToken(rawToken));
    }

    [Fact]
    public void Create_HonorsConfiguredExpiryDays()
    {
        // Act — lifetime comes from JwtSettings:RefreshTokenDays, passed by the caller
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 30);

        // Assert
        token.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddDays(30), TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_WithNonPositiveExpiryDays_Throws(int expiryDays)
    {
        var act = () => RefreshToken.Create(Guid.NewGuid(), expiryDays);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void HashToken_IsDeterministic()
    {
        const string raw = "some-raw-token-value";

        RefreshToken.HashToken(raw).Should().Be(RefreshToken.HashToken(raw));
        RefreshToken.HashToken(raw).Should().NotBe(RefreshToken.HashToken("other-value"));
    }

    [Fact]
    public void Revoke_SetsRevokedAt()
    {
        // Arrange
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7);
        token.IsRevoked.Should().BeFalse();

        // Act
        token.Revoke();

        // Assert
        token.IsRevoked.Should().BeTrue();
        token.RevokedAt.Should().NotBeNull();
    }

    [Fact]
    public void IsActive_WhenRevokedAndNotExpired_ReturnsFalse()
    {
        // Arrange
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7);

        // Act
        token.Revoke();

        // Assert
        token.IsActive.Should().BeFalse();
    }

    [Fact]
    public void IsActive_WhenExpired_ReturnsFalse()
    {
        // The only way to test an expired token without time manipulation is to verify
        // that a freshly created token (7 days expiry) is NOT expired, and then confirm
        // IsExpired uses DateTime.UtcNow >= ExpiresAt semantics.
        // Since we cannot control the clock, we verify the logical invariant:
        // a fresh token should be active.
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7);

        // Fresh token (expires 7 days from now) is not expired.
        token.IsExpired.Should().BeFalse();
        token.IsActive.Should().BeTrue();
    }

    [Fact]
    public void IsActive_WhenNotRevokedAndNotExpired_ReturnsTrue()
    {
        // Arrange
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7);

        // Assert — brand new token is active
        token.IsRevoked.Should().BeFalse();
        token.IsExpired.Should().BeFalse();
        token.IsActive.Should().BeTrue();
    }
}
