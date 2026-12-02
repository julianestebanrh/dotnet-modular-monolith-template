using Microsoft.Extensions.Logging.Abstractions;
using ModularMonolith.Api.Infrastructure;
using Npgsql;
using Testcontainers.PostgreSql;

namespace ModularMonolith.IntegrationTests.Production;

public sealed class StartupMigrationLockTransientTests
{
    [Fact]
    public async Task TransientTooManyClients_IsRetriedWithinDeadline()
    {
        // Own container so exhausting max_connections cannot affect the shared fixture.
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=20").Build();
        await postgres.StartAsync();
        var hogConnectionString = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Pooling = false }.ConnectionString;
        var hogs = new List<NpgsqlConnection>();
        try
        {
            while (true)
            {
                var hog = new NpgsqlConnection(hogConnectionString);
                try
                {
                    await hog.OpenAsync();
                    hogs.Add(hog);
                }
                catch (PostgresException ex) when (ex.SqlState == "53300")
                {
                    await hog.DisposeAsync();
                    break;
                }
            }

            var acquire = StartupMigrationLock.AcquireAsync(
                postgres.GetConnectionString(), TimeSpan.FromSeconds(30), NullLogger.Instance);
            await Task.Delay(TimeSpan.FromSeconds(2));
            foreach (var hog in hogs)
                await hog.DisposeAsync();
            hogs.Clear();

            await using var held = await acquire.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            foreach (var hog in hogs)
                await hog.DisposeAsync();
        }
    }
}
