using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Production;

[Collection("Integration")]
public sealed class RecoveryRehearsalTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task ConcurrentStartup_AfterSerialBootstrap_ReusesHistoryAndSeedsOnce()
    {
        var connection = await fixture.CreateRehearsalDatabaseAsync();
        // First migration/startup is deliberately serialized. An empty-database contention
        // probe observed duplicate DDL despite history lock commands; do not promise that safe.
        await using (var bootstrap = fixture.CreateRehearsalFactory(connection))
        {
            using var client = bootstrap.CreateClient();
            (await client.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        var locks = new MigrationLockObserver();
        await using var first = fixture.CreateRehearsalFactory(connection, locks);
        await using var second = fixture.CreateRehearsalFactory(connection, locks);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpClient> StartAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
        {
            await start.Task;
            return factory.CreateClient();
        }
        var starts = new[] { Task.Run(() => StartAsync(first)), Task.Run(() => StartAsync(second)) };
        start.SetResult();
        var clients = await Task.WhenAll(starts).WaitAsync(TimeSpan.FromMinutes(2));
        try
        {
            foreach (var client in clients)
                (await client.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK);
            locks.Count.Should().BeGreaterThanOrEqualTo(4, "both startups migrate Shared and Identity with history-table locks");
            using var scope = first.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            foreach (var context in scope.ServiceProvider.GetServices<IOutboxContext>().Cast<DbContext>())
                (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            var roles = await db.Roles.ToDictionaryAsync(r => r.Id, r => r.Name!);
            roles.Values.Should().BeEquivalentTo(Roles.All);
            var claims = await db.RoleClaims.Where(c => c.ClaimType == "permissions").ToListAsync();
            foreach (var (role, permissions) in RolePermissions.Mapping)
                claims.Where(c => roles[c.RoleId] == role).Select(c => c.ClaimValue)
                    .Should().BeEquivalentTo(permissions);
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task DumpRestore_PreservesIdentityOutboxAndKeyRing_AndStartsApi()
    {
        var source = await fixture.CreateRehearsalDatabaseAsync();
        var target = await fixture.CreateRehearsalDatabaseAsync();
        var userId = Guid.NewGuid();
        var email = $"restore-{userId:N}@example.test";
        const string password = "Rehearsal-only1!";
        var jti = Guid.NewGuid().ToString();
        Guid messageId;
        string protectedPayload;
        List<int> keyIds;
        await using (var app = fixture.CreateRehearsalFactory(source))
        {
            using var client = app.CreateClient();
            using var scope = app.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var user = ApplicationUser.Create(email, $"restore-{userId:N}", now);
            user.EmailConfirmed = true;
            (await users.CreateAsync(user, password)).Succeeded.Should().BeTrue();
            userId = user.Id;
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            db.RevokedAccessTokens.Add(RevokedAccessToken.Create(jti, now.AddMinutes(15), now));
            var message = OutboxMessage.Create(new { Rehearsal = true }, now);
            // Archive sentinel: workers must not dispatch synthetic test content.
            message.ProcessedOnUtc = now;
            messageId = message.Id;
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
            protectedPayload = app.Services.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("restore-rehearsal").Protect("synthetic-payload");
            keyIds = await scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>()
                .DataProtectionKeys.Select(k => k.Id).ToListAsync();
            keyIds.Should().NotBeEmpty();
        }

        // Both database names are generated by the fixture; no operator connection is accepted.
        await fixture.DumpRestoreRehearsalAsync(source, target);

        await using var restored = fixture.CreateRehearsalFactory(target);
        using var restoredClient = restored.CreateClient();
        (await restoredClient.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK);
        using var verify = restored.Services.CreateScope();
        var identity = verify.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        (await identity.Users.CountAsync(u => u.Id == userId)).Should().Be(1);
        (await identity.RevokedAccessTokens.CountAsync(t => t.Jti == jti)).Should().Be(1);
        (await identity.OutboxMessages.CountAsync(m => m.Id == messageId && m.ProcessedOnUtc != null)).Should().Be(1);
        var restoredKeys = await verify.ServiceProvider.GetRequiredService<SharedAuditDbContext>()
            .DataProtectionKeys.Select(k => k.Id).ToListAsync();
        restoredKeys.Should().Contain(keyIds);
        restored.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("restore-rehearsal")
            .Unprotect(protectedPayload).Should().Be("synthetic-payload");
        var login = await restoredClient.PostAsJsonAsync("/api/v1/auth/login", new { Email = email, Password = password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RehearsalHelpers_RejectDatabasesNotCreatedByFixture()
    {
        const string unrelated = "Host=localhost;Database=not_owned;Username=synthetic";
        var start = () => fixture.CreateRehearsalFactory(unrelated);
        start.Should().Throw<ArgumentException>();
        var restore = () => fixture.DumpRestoreRehearsalAsync(unrelated, unrelated);
        await restore.Should().ThrowAsync<ArgumentException>();
    }

    private sealed class MigrationLockObserver : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _bothAtLock = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("LOCK TABLE", StringComparison.Ordinal))
            {
                command.CommandText.Should().Contain("__EFMigrationsHistory").And.Contain("ACCESS EXCLUSIVE MODE");
                var arrival = Interlocked.Increment(ref _count);
                if (arrival == 2) _bothAtLock.SetResult();
                // Force both startups to reach their first history lock before either executes it.
                // This tests contention, not two accidentally sequential successful starts.
                if (arrival <= 2) await _bothAtLock.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
