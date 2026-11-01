using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class LogoutDenylistRecoveryTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Logout_AfterDenylistWriteFailure_RetryRevokesAccessTokenAndRefreshStaysRevoked()
    {
        var cache = new FailFirstDenylistWriteCache(fixture.Factory.Services.GetRequiredService<ICacheService>());
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<ICacheService>(cache)));
        using var client = factory.CreateClient();
        string token;
        string rawRefresh;
        using (var scope = factory.Services.CreateScope())
        {
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var user = ApplicationUser.Create($"retry-{Guid.NewGuid():N}@example.test", $"retry-{Guid.NewGuid():N}", now);
            var refresh = RefreshToken.Create(user.Id, 7, now);
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            db.Users.Add(user);
            db.RefreshTokens.Add(refresh.Entity);
            await db.SaveChangesAsync();
            rawRefresh = refresh.RawToken;
            token = scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user.Id, user.Email!, []);
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var failed = await client.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = rawRefresh });
        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        failed.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(1));
        failed.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var body = await failed.Content.ReadAsStringAsync();
        body.Should().NotContain("private-write-failure").And.NotContain(token).And.NotContain(rawRefresh);
        cache.SuccessfulWrites.Should().Be(0);

        // Public refresh endpoint proves the DB commit survived the denylist failure.
        using var refreshRejected = await client.PostAsJsonAsync("api/v1/auth/refresh", new { refreshToken = rawRefresh });
        refreshRejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var retry = await client.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = rawRefresh });
        retry.StatusCode.Should().Be(HttpStatusCode.NoContent);
        cache.SuccessfulWrites.Should().Be(1);
        using var rejected = await client.GetAsync("api/v1/auth/me");
        rejected.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        rejected.Headers.RetryAfter.Should().BeNull();
    }

    private sealed class FailFirstDenylistWriteCache(ICacheService inner) : ICacheService
    {
        private bool _failed;
        public int SuccessfulWrites { get; private set; }
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => inner.GetAsync<T>(key, ct);
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);
        public Task RemoveAsync(string key, CancellationToken ct = default) => inner.RemoveAsync(key, ct);
        public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken ct = default)
        {
            if (key.StartsWith("revoked-jti:", StringComparison.Ordinal))
            {
                if (!_failed)
                {
                    _failed = true;
                    throw new InvalidOperationException("private-write-failure");
                }
                await inner.SetAsync(key, value, expiry, ct);
                SuccessfulWrites++;
                return;
            }
            await inner.SetAsync(key, value, expiry, ct);
        }
    }
}
