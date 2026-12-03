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
/// Registration saves the user, its role and the Outbox rows. UserManager saves on its own, so the handler
/// must wrap the sequence in one transaction: a failure at any step must leave nothing behind.
/// </summary>
[Collection("Integration")]
public sealed class RegisterAtomicityTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Register_WhenOutboxInsertFails_LeavesNoUserRoleOrOutboxRow()
    {
        var email = NewEmail();
        await using var trigger = await FailingTrigger.CreateAsync(fixture, "identity.outbox_messages", "content::text", email);

        using var response = await RegisterAsync(email);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        await AssertNothingPersistedAsync(email);
    }

    [Fact]
    public async Task Register_WhenRoleAssignmentFails_LeavesNoUserOrOutboxRow()
    {
        var email = NewEmail();
        // The role row references the new user's id; reject it by user email through the users table lookup.
        await using var trigger = await FailingTrigger.CreateRoleTriggerAsync(fixture, email);

        using var response = await RegisterAsync(email);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        await AssertNothingPersistedAsync(email);
    }

    [Fact]
    public async Task Register_Success_PersistsUserRoleAndBothOutboxRowsTogether()
    {
        var email = NewEmail();

        using var response = await RegisterAsync(email);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var scope = fixture.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await manager.FindByEmailAsync(email);
        user.Should().NotBeNull();
        (await manager.GetRolesAsync(user!)).Should().Contain("User");
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var types = await db.Database
            .SqlQuery<string>($"SELECT type AS \"Value\" FROM identity.outbox_messages WHERE content::text LIKE {"%" + email + "%"}")
            .ToListAsync();
        types.Should().BeEquivalentTo("identity.user-registered", "identity.email-confirmation-requested");
    }

    private async Task AssertNothingPersistedAsync(string email)
    {
        using var scope = fixture.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await manager.FindByEmailAsync(email)).Should().BeNull("a failed registration must not leave a user behind");
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var outbox = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM identity.outbox_messages WHERE content::text LIKE {"%" + email + "%"}")
            .SingleAsync();
        outbox.Should().Be(0);
    }

    private Task<HttpResponseMessage> RegisterAsync(string email) =>
        fixture.Client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password = "Password1!", userName = $"user_{Guid.NewGuid():N}" });

    private static string NewEmail() => $"atomic_{Guid.NewGuid():N}@example.com";

    /// <summary>Test-only trigger that rejects inserts containing a unique marker; dropped on dispose.</summary>
    private sealed class FailingTrigger : IAsyncDisposable
    {
        private readonly IntegrationTestFixture _fixture;
        private readonly string _table;
        private readonly string _name;

        private FailingTrigger(IntegrationTestFixture fixture, string table, string name)
        {
            _fixture = fixture;
            _table = table;
            _name = name;
        }

        public static async Task<FailingTrigger> CreateAsync(IntegrationTestFixture fixture, string table, string expression, string marker)
        {
            var name = $"fail_{Guid.NewGuid():N}";
            await ExecuteAsync(fixture, $"""
                CREATE FUNCTION public.{name}() RETURNS trigger AS $$
                BEGIN
                  IF NEW.{expression} LIKE '%{marker}%' THEN RAISE EXCEPTION 'test-injected failure'; END IF;
                  RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER {name} BEFORE INSERT ON {table} FOR EACH ROW EXECUTE FUNCTION public.{name}();
                """);
            return new FailingTrigger(fixture, table, name);
        }

        public static async Task<FailingTrigger> CreateRoleTriggerAsync(IntegrationTestFixture fixture, string email)
        {
            var name = $"fail_{Guid.NewGuid():N}";
            await ExecuteAsync(fixture, $"""
                CREATE FUNCTION public.{name}() RETURNS trigger AS $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM identity."AspNetUsers" u WHERE u.id = NEW.user_id AND u.email = '{email}')
                  THEN RAISE EXCEPTION 'test-injected failure'; END IF;
                  RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER {name} BEFORE INSERT ON identity."AspNetUserRoles" FOR EACH ROW EXECUTE FUNCTION public.{name}();
                """);
            return new FailingTrigger(fixture, "identity.\"AspNetUserRoles\"", name);
        }

        public async ValueTask DisposeAsync() => await ExecuteAsync(_fixture,
            $"DROP TRIGGER IF EXISTS {_name} ON {_table}; DROP FUNCTION IF EXISTS public.{_name}();");

        private static async Task ExecuteAsync(IntegrationTestFixture fixture, string sql)
        {
            using var scope = fixture.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }
}
