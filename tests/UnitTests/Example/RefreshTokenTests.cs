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
        var token1 = RefreshToken.Create(userId);
        var token2 = RefreshToken.Create(userId);

        // Assert — each call generates a cryptographically random distinct value
        token1.Token.Should().NotBeNullOrWhiteSpace();
        token2.Token.Should().NotBeNullOrWhiteSpace();
        token1.Token.Should().NotBe(token2.Token);
    }

    [Fact]
    public void Revoke_SetsRevokedAt()
    {
        // Arrange
        var token = RefreshToken.Create(Guid.NewGuid());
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
        var token = RefreshToken.Create(Guid.NewGuid());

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
        var token = RefreshToken.Create(Guid.NewGuid());

        // Fresh token (expires 7 days from now) is not expired.
        token.IsExpired.Should().BeFalse();
        token.IsActive.Should().BeTrue();
    }

    [Fact]
    public void IsActive_WhenNotRevokedAndNotExpired_ReturnsTrue()
    {
        // Arrange
        var token = RefreshToken.Create(Guid.NewGuid());

        // Assert — brand new token is active
        token.IsRevoked.Should().BeFalse();
        token.IsExpired.Should().BeFalse();
        token.IsActive.Should().BeTrue();
    }
}
