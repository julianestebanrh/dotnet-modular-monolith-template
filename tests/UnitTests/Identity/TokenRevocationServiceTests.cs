using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;

namespace ModularMonolith.UnitTests.Identity;

public sealed class TokenRevocationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static TimeProvider FrozenClock()
    {
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(Now);
        return clock;
    }
    private static IdentityModuleDbContext CreateContext() => new(
        new DbContextOptionsBuilder<IdentityModuleDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=1")
            .Options);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task IsRevokedAsync_BlankJti_SkipsDatabase(string? jti)
    {
        // Unreachable connection: any accidental database access fails this test.
        using var db = CreateContext();
        var sut = new TokenRevocationService(db, FrozenClock());
        (await sut.IsRevokedAsync(jti!)).Should().BeFalse();
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task RevokeAsync_PastOrCurrentExpiry_SkipsDatabase(int seconds)
    {
        using var db = CreateContext();
        var sut = new TokenRevocationService(db, FrozenClock());
        await sut.RevokeAsync(Guid.NewGuid().ToString(), Now.AddSeconds(seconds));
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task RevokeAsync_BlankJti_RejectsWithoutDatabase(string? jti)
    {
        using var db = CreateContext();
        var sut = new TokenRevocationService(db, FrozenClock());
        var act = () => sut.RevokeAsync(jti!, Now.AddMinutes(5));
        await act.Should().ThrowAsync<ArgumentException>();
        db.ChangeTracker.Entries().Should().BeEmpty();
    }
}
