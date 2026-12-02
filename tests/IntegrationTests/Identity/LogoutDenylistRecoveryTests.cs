using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErrorOr;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.Logout;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class LogoutDenylistRecoveryTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Logout_CommitsBothRevocations_WithoutWritingRedis()
    {
        var session = await NewSessionAsync();
        using var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
        using var logout = await client.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = session.Refresh });
        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await logout.Content.ReadAsStringAsync()).Should().BeEmpty();
        await AssertRevokedAsync(session);
        using var scope = fixture.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ICacheService>().ExistsAsync($"revoked-jti:{session.Jti}")).Should().BeFalse();
    }

    [Fact]
    public async Task RetriedLogoutCommand_IsIdempotent()
    {
        var session = await NewSessionAsync();
        await LogoutAsync(fixture.Factory.Services, session);
        await LogoutAsync(fixture.Factory.Services, session);
        await AssertRevokedAsync(session);
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        (await db.RevokedAccessTokens.CountAsync(t => t.Jti == session.Jti)).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentLogouts_BothSucceed_WhenRevocationInsertOrRefreshUpdateRaces(bool sameRefresh)
    {
        var first = await NewSessionAsync();
        var second = first;
        if (!sameRefresh)
        {
            using var scope = fixture.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            var refresh = RefreshToken.Create(first.UserId, 7, DateTime.UtcNow);
            db.RefreshTokens.Add(refresh.Entity);
            await db.SaveChangesAsync();
            second = first with { Refresh = refresh.RawToken };
        }
        var barrier = new RevocationBarrier();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<ITokenRevocationService>(sp => new GatedRevocations(
                ActivatorUtilities.CreateInstance<TokenRevocationService>(sp), barrier))));
        using var firstClient = factory.CreateClient();
        using var secondClient = factory.CreateClient();
        firstClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.Access);
        secondClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.Access);
        var responses = await Task.WhenAll(
            firstClient.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = first.Refresh }),
            secondClient.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = second.Refresh }));
        foreach (var response in responses)
        {
            using (response)
            {
                response.StatusCode.Should().Be(HttpStatusCode.NoContent);
                (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
            }
        }
        await AssertRevokedAsync(first);
        await AssertRevokedAsync(second);
        using var check = fixture.CreateScope();
        (await check.ServiceProvider.GetRequiredService<IdentityModuleDbContext>().RevokedAccessTokens.CountAsync(t => t.Jti == first.Jti)).Should().Be(1);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "EF1002", Justification = "DDL identifiers and JTI are generated GUIDs, never external input.")]
    public async Task Logout_WhenRevocationInsertFails_RollsBackRefreshRevocation()
    {
        var session = await NewSessionAsync();
        var name = $"logout_fail_{Guid.NewGuid():N}";
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE FUNCTION public.{name}() RETURNS trigger AS $$
            BEGIN
              IF NEW.jti = '{session.Jti}' THEN RAISE EXCEPTION 'test-injected failure'; END IF;
              RETURN NEW;
            END $$ LANGUAGE plpgsql;
            CREATE TRIGGER {name} BEFORE INSERT ON identity.revoked_access_tokens FOR EACH ROW EXECUTE FUNCTION public.{name}();
            """);
        try
        {
            using var client = fixture.Factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
            using var logout = await client.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = session.Refresh });
            logout.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            using var me = await client.GetAsync("api/v1/auth/me");
            me.StatusCode.Should().Be(HttpStatusCode.OK);
            using var refresh = await fixture.Client.PostAsJsonAsync("api/v1/auth/refresh", new { refreshToken = session.Refresh });
            refresh.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER {name} ON identity.revoked_access_tokens; DROP FUNCTION public.{name}();");
        }
    }

    [Fact]
    public async Task Checker_HasNoTrackingSideEffects_AndHonorsCancellation()
    {
        var session = await NewSessionAsync();
        await LogoutAsync(fixture.Factory.Services, session);
        using var scope = fixture.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ITokenRevocationService>();
        (await service.IsRevokedAsync(session.Jti)).Should().BeTrue();
        scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>().ChangeTracker.Entries().Should().BeEmpty();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var act = () => service.IsRevokedAsync(session.Jti, cancellation.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task LogoutAsync(IServiceProvider provider, Session session)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<LogoutCommand, Success>>()
            .Handle(new LogoutCommand(session.Refresh, session.Jti, session.Expires, session.UserId), CancellationToken.None);
        result.IsError.Should().BeFalse();
    }

    private async Task AssertRevokedAsync(Session session)
    {
        using var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
        using var rejected = await client.GetAsync("api/v1/auth/me");
        rejected.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var refresh = await fixture.Client.PostAsJsonAsync("api/v1/auth/refresh", new { refreshToken = session.Refresh });
        refresh.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<Session> NewSessionAsync()
    {
        using var scope = fixture.CreateScope();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var user = ApplicationUser.Create($"logout-{Guid.NewGuid():N}@example.test", $"logout_{Guid.NewGuid():N}", now);
        var refresh = RefreshToken.Create(user.Id, 7, now);
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        db.Users.Add(user);
        db.RefreshTokens.Add(refresh.Entity);
        await db.SaveChangesAsync();
        var access = scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user.Id, user.Email!, []);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(access);
        return new Session(user.Id, access, refresh.RawToken, jwt.Id, new DateTimeOffset(jwt.ValidTo));
    }

    private sealed record Session(Guid UserId, string Access, string Refresh, string Jti, DateTimeOffset Expires);
    [Fact]
    public async Task RevocationCheckFailure_NeverAuthenticates()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<ITokenRevocationService, ThrowingRevocations>()));
        using var scope = factory.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IJwtService>()
            .GenerateAccessToken(Guid.NewGuid(), $"check_{Guid.NewGuid():N}@example.test", []);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);

        using var response = await client.GetAsync("api/v1/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("probe db down");
    }

    private sealed class ThrowingRevocations : ITokenRevocationService
    {
        public Task RevokeAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default) =>
            throw new InvalidOperationException("probe db down");
    }

    private sealed class RevocationBarrier
    {
        private int _arrivals;
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task WaitAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _arrivals) == 2) _ready.TrySetResult();
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
    }
    private sealed class GatedRevocations(ITokenRevocationService inner, RevocationBarrier barrier) : ITokenRevocationService
    {
        public Task<bool> IsRevokedAsync(string jti, CancellationToken ct = default) => inner.IsRevokedAsync(jti, ct);
        public async Task RevokeAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken ct = default)
        {
            await inner.RevokeAsync(jti, expiresAtUtc, ct);
            await barrier.WaitAsync(ct);
        }
    }
}
