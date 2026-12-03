using System.Data.Common;
using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Outbox;
using Npgsql;

namespace ModularMonolith.IntegrationTests.Production;

[Collection("Integration")]
public sealed class MigrationRaceTests(IntegrationTestFixture fixture)
{
    // ASCII "MMStartu" (ModularMonolith startup), encoded big-endian as a signed bigint.
    private const long LockKey = 0x4D4D537461727475;

    [Fact]
    public async Task FreshDatabase_TwoConcurrentHosts_MigrateAndSeedOnce()
    {
        NpgsqlConnection.ClearAllPools();
        var connection = await fixture.CreateRehearsalDatabaseAsync();
        var barrier = new FirstHistoryBarrier(connection);
        await using var first = fixture.CreateRehearsalFactory(connection, barrier);
        await using var second = fixture.CreateRehearsalFactory(connection, barrier);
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
            barrier.Arrivals.Should().BeGreaterThanOrEqualTo(2);
            using var scope = first.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            (await scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>().Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            foreach (var context in scope.ServiceProvider.GetServices<IOutboxContext>().Cast<DbContext>())
                (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            var roles = await db.Roles.ToDictionaryAsync(r => r.Id, r => r.Name!);
            roles.Values.Should().BeEquivalentTo(Roles.All);
            var claims = await db.RoleClaims.ToListAsync();
            claims.Should().OnlyContain(c => c.ClaimType == "permissions");
            foreach (var (role, permissions) in RolePermissions.Mapping)
                claims.Where(c => roles[c.RoleId] == role).Select(c => c.ClaimValue)
                    .Should().BeEquivalentTo(permissions);
            await AssertLockAvailableAsync(connection);
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task HeldLock_StartupTimesOutWithoutSecretsOrMigrating()
    {
        NpgsqlConnection.ClearAllPools();
        var connectionString = await fixture.CreateRehearsalDatabaseAsync();
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT pg_advisory_lock({LockKey})", holder);
        await command.ExecuteNonQueryAsync();
        try
        {
            await using var app = fixture.CreateRehearsalFactory(connectionString).WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["StartupMigrations:LockTimeoutSeconds"] = "1"
                })));
            var clock = Stopwatch.StartNew();
            var start = () => Task.Run(() => app.CreateClient());
            var failure = await start.Should().ThrowAsync<InvalidOperationException>();
            failure.Which.Message.Should().Be("Timed out waiting for the startup migration lock. Check the migration holder and StartupMigrations:LockTimeoutSeconds.");
            failure.Which.Message.Should().NotContain(connectionString);
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
            command.CommandText = "SELECT count(*) FROM information_schema.tables WHERE table_schema IN ('shared', 'identity')";
            (await command.ExecuteScalarAsync()).Should().Be(0L);
        }
        finally
        {
            command.CommandText = $"SELECT pg_advisory_unlock({LockKey})";
            await command.ExecuteScalarAsync();
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task NonPositiveTimeout_FailsBeforeMigration(string timeout)
    {
        var connection = await fixture.CreateRehearsalDatabaseAsync();
        await using var app = fixture.CreateRehearsalFactory(connection).WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StartupMigrations:LockTimeoutSeconds"] = timeout
            })));
        var start = () => Task.Run(() => app.CreateClient());
        var failure = await start.Should().ThrowAsync<OptionsValidationException>();
        failure.Which.Failures.Should().Contain("StartupMigrations:LockTimeoutSeconds must be positive.");
        await using var probe = new NpgsqlConnection(connection);
        await probe.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema IN ('shared', 'identity')", probe);
        (await command.ExecuteScalarAsync()).Should().Be(0L);
    }

    [Fact]
    public async Task FailedMigration_ReleasesStartupLock()
    {
        var connection = await fixture.CreateRehearsalDatabaseAsync();
        await using var app = fixture.CreateRehearsalFactory(connection, new RejectMigration());
        var start = () => Task.Run(() => app.CreateClient());
        (await start.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("Synthetic migration failure.");
        await AssertLockAvailableAsync(connection);
    }

    private sealed class RejectMigration : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("LOCK TABLE", StringComparison.Ordinal)
                ? throw new InvalidOperationException("Synthetic migration failure.")
                : ValueTask.FromResult(result);
    }

    private static async Task AssertLockAvailableAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({LockKey})", connection);
        (await command.ExecuteScalarAsync()).Should().Be(true);
        command.CommandText = $"SELECT pg_advisory_unlock({LockKey})";
        (await command.ExecuteScalarAsync()).Should().Be(true);
    }

    private sealed class FirstHistoryBarrier(string connectionString) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;
        public int Arrivals => Volatile.Read(ref _arrivals);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("LOCK TABLE", StringComparison.Ordinal)) return result;
            var arrival = Interlocked.Increment(ref _arrivals);
            if (arrival == 2) _both.TrySetResult();
            if (arrival > 2) return result;
            // A session startup lock deliberately prevents the second host reaching history SQL.
            // Observe its granted lock instead of deadlocking the protected implementation.
            await using var probe = new NpgsqlConnection(connectionString);
            await probe.OpenAsync(cancellationToken);
            await using var query = new NpgsqlCommand(
                $"SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND granted AND classid = {LockKey >> 32}::oid AND objid = {LockKey & uint.MaxValue}::oid AND objsubid = 1 AND database = (SELECT oid FROM pg_database WHERE datname = current_database()))", probe);
            if (!(bool)(await query.ExecuteScalarAsync(cancellationToken))!)
                await _both.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            return result;
        }
    }
}
