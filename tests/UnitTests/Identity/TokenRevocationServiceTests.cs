using System.Diagnostics.CodeAnalysis;
using FluentAssertions;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Shared.Application.Ports;
using NSubstitute;

namespace ModularMonolith.UnitTests.Identity;

/// <summary>
/// Unit tests for the JTI denylist backing service. The service is a thin wrapper around
/// ICacheService: every state transition (revoke / check-revoked) maps to one cache call
/// with deterministic key format and TTL semantics.
///
/// Critical contract verified here: a token whose expiry is already in the past (or right now)
/// MUST NOT be denylisted. Caching an already-dead token would either:
///   (a) succeed and waste a cache entry, or
///   (b) fail with a non-positive TTL on some ICacheService implementations.
/// Either way the cache write is pointless — the JWT lifetime validator already rejects the
/// token. We skip the write entirely.
/// </summary>
public sealed class TokenRevocationServiceTests
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Returns a TimeProvider whose GetUtcNow() yields <paramref name="now"/>.</summary>
    private static TimeProvider FrozenTimeProvider(DateTimeOffset now)
    {
        var timeProvider = Substitute.For<TimeProvider>();
        timeProvider.GetUtcNow().Returns(now);
        return timeProvider;
    }

    [Fact]
    public async Task RevokeAsync_WhenExpiryIsInTheFuture_CallsCacheSetWithPositiveTtl()
    {
        // Arrange
        var cache = Substitute.For<ICacheService>();
        var timeProvider = FrozenTimeProvider(FixedUtcNow);
        var sut = new TokenRevocationService(cache, timeProvider);

        const string jti = "f9e8d7c6-b5a4-4398-8700-112233445566";
        var expiresAt = FixedUtcNow.AddMinutes(10);

        // Act
        await sut.RevokeAsync(jti, expiresAt);

        // Assert — one SetAsync call, namespaced key, positive TTL matching the remaining lifetime
        await cache.Received(1).SetAsync(
            $"revoked-jti:{jti}",
            true,
            Arg.Is<TimeSpan>(ttl => ttl > TimeSpan.Zero && ttl <= TimeSpan.FromMinutes(10)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RevokeAsync_WhenExpiryIsInThePast_DoesNotCallCacheSet()
    {
        // Arrange — token expired one minute ago; caching it would be pointless
        var cache = Substitute.For<ICacheService>();
        var timeProvider = FrozenTimeProvider(FixedUtcNow);
        var sut = new TokenRevocationService(cache, timeProvider);

        const string jti = "past-token-jti";
        var expiresAt = FixedUtcNow.AddMinutes(-1);

        // Act
        await sut.RevokeAsync(jti, expiresAt);

        // Assert — no cache write for an already-expired token
        await cache.DidNotReceiveWithAnyArgs().SetAsync<bool>(default!, default, default, default!);
    }

    [Fact]
    public async Task RevokeAsync_WhenExpiryEqualsNow_DoesNotCallCacheSet()
    {
        // Arrange — boundary: expiry == now. The token is invalid the instant we try to cache it
        // (JwtSettings:ClockSkew = Zero). A zero-TTL SetAsync could be misinterpreted by some
        // ICacheService backends. We never get there — we skip the write.
        var cache = Substitute.For<ICacheService>();
        var timeProvider = FrozenTimeProvider(FixedUtcNow);
        var sut = new TokenRevocationService(cache, timeProvider);

        const string jti = "now-token-jti";

        // Act
        await sut.RevokeAsync(jti, FixedUtcNow);

        // Assert
        await cache.DidNotReceiveWithAnyArgs().SetAsync<bool>(default!, default, default, default!);
    }

    [Fact]
    public async Task IsRevokedAsync_DelegatesToCacheExistsWithNamespacedKey()
    {
        // Arrange
        var cache = Substitute.For<ICacheService>();
        cache.ExistsAsync($"revoked-jti:lookup-jti").Returns(true);
        var timeProvider = FrozenTimeProvider(FixedUtcNow);
        var sut = new TokenRevocationService(cache, timeProvider);

        // Act
        var revoked = await sut.IsRevokedAsync("lookup-jti");

        // Assert — exact key format and direct delegation to ExistsAsync
        revoked.Should().BeTrue();
        await cache.Received(1).ExistsAsync("revoked-jti:lookup-jti", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IsRevokedAsync_WhenCacheMiss_ReturnsFalse()
    {
        // Arrange
        var cache = Substitute.For<ICacheService>();
        cache.ExistsAsync(Arg.Any<string>()).Returns(false);
        var timeProvider = FrozenTimeProvider(FixedUtcNow);
        var sut = new TokenRevocationService(cache, timeProvider);

        // Act
        var revoked = await sut.IsRevokedAsync("never-revoked");

        // Assert
        revoked.Should().BeFalse();
    }

    [Fact]
    [SuppressMessage("Performance", "CA1806", Justification = "Tests that the token is forwarded, not exception behavior")]
    public async Task RevokeAsync_PassesCancellationTokenThrough()
    {
        // Arrange — verify the token flows through to the cache. We don't cancel here (that
        // would test ICacheService itself, not this wrapper); we just confirm the same instance
        // is forwarded.
        var cache = Substitute.For<ICacheService>();
        var timeProvider = FrozenTimeProvider(FixedUtcNow);
        var sut = new TokenRevocationService(cache, timeProvider);

        using var cts = new CancellationTokenSource();
        var expiresAt = FixedUtcNow.AddMinutes(5);

        // Act
        await sut.RevokeAsync("ct-jti", expiresAt, cts.Token);

        // Assert — the CancellationToken we supplied reaches ICacheService.SetAsync
        await cache.Received(1).SetAsync(
            "revoked-jti:ct-jti",
            true,
            Arg.Any<TimeSpan>(),
            cts.Token);
    }
}
