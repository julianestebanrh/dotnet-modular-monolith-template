using ModularMonolith.Modules.Identity.Domain;

namespace ModularMonolith.UnitTests.Example;

public sealed class RefreshTokenTests
{
    private static readonly DateTime UtcNow = new(2024, 1, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Create_GeneratesUniqueToken()
    {
        var userId = Guid.NewGuid();

        var (token1, raw1) = RefreshToken.Create(userId, expiryDays: 7, UtcNow);
        var (token2, raw2) = RefreshToken.Create(userId, expiryDays: 7, UtcNow);

        raw1.Should().NotBeNullOrWhiteSpace();
        raw2.Should().NotBeNullOrWhiteSpace();
        raw1.Should().NotBe(raw2);
        token1.Token.Should().NotBe(token2.Token);
    }

    [Fact]
    public void Create_StoresHashNotRawToken()
    {
        var (entity, rawToken) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7, UtcNow);

        entity.Token.Should().NotBe(rawToken);
        entity.Token.Should().Be(RefreshToken.HashToken(rawToken));
    }

    [Fact]
    public void Create_HonorsConfiguredExpiryDays()
    {
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 30, UtcNow);

        token.ExpiresAt.Should().Be(UtcNow.AddDays(30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_WithNonPositiveExpiryDays_Throws(int expiryDays)
    {
        var act = () => RefreshToken.Create(Guid.NewGuid(), expiryDays, UtcNow);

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
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7, UtcNow);
        token.IsRevoked.Should().BeFalse();

        token.Revoke(UtcNow);

        token.IsRevoked.Should().BeTrue();
        token.RevokedAt.Should().Be(UtcNow);
    }

    [Fact]
    public void IsActive_WhenRevoked_ReturnsFalse()
    {
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7, UtcNow);

        token.Revoke(UtcNow);

        token.IsActive(UtcNow).Should().BeFalse();
    }

    [Fact]
    public void IsActive_WhenExpired_ReturnsFalse()
    {
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7, UtcNow);

        var afterExpiry = UtcNow.AddDays(8);

        token.IsExpired(afterExpiry).Should().BeTrue();
        token.IsActive(afterExpiry).Should().BeFalse();
    }

    [Fact]
    public void IsActive_WhenNotRevokedAndNotExpired_ReturnsTrue()
    {
        var (token, _) = RefreshToken.Create(Guid.NewGuid(), expiryDays: 7, UtcNow);

        token.IsRevoked.Should().BeFalse();
        token.IsExpired(UtcNow).Should().BeFalse();
        token.IsActive(UtcNow).Should().BeTrue();
    }
}
