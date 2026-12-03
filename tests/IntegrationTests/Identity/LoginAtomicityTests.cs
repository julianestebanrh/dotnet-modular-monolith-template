using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;

namespace ModularMonolith.IntegrationTests.Identity;

/// <summary>
/// A successful login resets the failed-access counter and stores a refresh token. UserManager saves on
/// its own, so the handler must commit both together: if the token cannot be stored the counter must not reset.
/// </summary>
[Collection("Integration")]
public sealed class LoginAtomicityTests(IntegrationTestFixture fixture)
{
    private const string Password = "Password1!";

    [Fact]
    public async Task Login_WhenRefreshTokenInsertFails_KeepsFailedAccessCount()
    {
        var (email, userId) = await CreateConfirmedUserWithOneFailedAttemptAsync();
        await using var trigger = await FailingTrigger.CreateAsync(fixture, userId);

        using var response = await fixture.Client.PostAsJsonAsync("api/v1/auth/login", new { email, password = Password });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await ReadFailedCountAsync(userId)).Should().Be(1, "a login that stored no refresh token must not reset the counter");
    }

    [Fact]
    public async Task Login_Success_ResetsFailedAccessCountAndStoresRefreshToken()
    {
        var (email, userId) = await CreateConfirmedUserWithOneFailedAttemptAsync();

        using var response = await fixture.Client.PostAsJsonAsync("api/v1/auth/login", new { email, password = Password });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadFailedCountAsync(userId)).Should().Be(0);
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        (await db.RefreshTokens.CountAsync(t => t.UserId == userId)).Should().Be(1);
    }

    private async Task<(string Email, Guid UserId)> CreateConfirmedUserWithOneFailedAttemptAsync()
    {
        var email = $"loginatomic_{Guid.NewGuid():N}@example.com";
        using var scope = fixture.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = ApplicationUser.Create(email, $"user_{Guid.NewGuid():N}", DateTime.UtcNow);
        (await manager.CreateAsync(user, Password)).Succeeded.Should().BeTrue();
        var token = await manager.GenerateEmailConfirmationTokenAsync(user);
        (await manager.ConfirmEmailAsync(user, token)).Succeeded.Should().BeTrue();
        (await manager.AccessFailedAsync(user)).Succeeded.Should().BeTrue();
        return (email, user.Id);
    }

    private async Task<int> ReadFailedCountAsync(Guid userId)
    {
        using var scope = fixture.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await manager.FindByIdAsync(userId.ToString());
        return await manager.GetAccessFailedCountAsync(user!);
    }

    /// <summary>Test-only trigger rejecting refresh-token inserts for one user; dropped on dispose.</summary>
    private sealed class FailingTrigger : IAsyncDisposable
    {
        private readonly IntegrationTestFixture _fixture;
        private readonly string _name;

        private FailingTrigger(IntegrationTestFixture fixture, string name)
        {
            _fixture = fixture;
            _name = name;
        }

        public static async Task<FailingTrigger> CreateAsync(IntegrationTestFixture fixture, Guid userId)
        {
            var name = $"fail_{Guid.NewGuid():N}";
            await ExecuteAsync(fixture, $"""
                CREATE FUNCTION public.{name}() RETURNS trigger AS $$
                BEGIN
                  IF NEW.user_id = '{userId}' THEN RAISE EXCEPTION 'test-injected failure'; END IF;
                  RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER {name} BEFORE INSERT ON identity.refresh_tokens FOR EACH ROW EXECUTE FUNCTION public.{name}();
                """);
            return new FailingTrigger(fixture, name);
        }

        public async ValueTask DisposeAsync() => await ExecuteAsync(_fixture,
            $"DROP TRIGGER IF EXISTS {_name} ON identity.refresh_tokens; DROP FUNCTION IF EXISTS public.{_name}();");

        private static async Task ExecuteAsync(IntegrationTestFixture fixture, string sql)
        {
            using var scope = fixture.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }
}
