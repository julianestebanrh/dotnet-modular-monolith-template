using System.Diagnostics;
using Npgsql;

namespace ModularMonolith.Api.Infrastructure;

internal sealed class StartupMigrationOptions
{
    public int LockTimeoutSeconds { get; init; } = 300;
}

internal static class StartupMigrationOptionsExtensions
{
    public static IServiceCollection AddStartupMigrations(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<StartupMigrationOptions>()
            .Bind(configuration.GetSection("StartupMigrations"))
            .Validate(options => options.LockTimeoutSeconds > 0,
                "StartupMigrations:LockTimeoutSeconds must be positive.")
            .ValidateOnStart();
        return services;
    }
}

/// <summary>A dedicated, session-stable connection serializes all module migrations AND seeding.</summary>
internal sealed class StartupMigrationLock(NpgsqlConnection connection, ILogger logger) : IAsyncDisposable
{
    // ASCII "MMStartu" (ModularMonolith startup), encoded big-endian as a signed bigint.
    // Keep stable across releases; adopters sharing a DB with other advisory-lock users must use distinct keys.
    internal const long Key = 0x4D4D537461727475;
    private static readonly Action<ILogger, Exception?> LogWaiting = LoggerMessage.Define(
        LogLevel.Information, new EventId(2100, "StartupMigrationWaiting"), "Waiting for the startup migration lock");
    private static readonly Action<ILogger, long, Exception?> LogAcquired = LoggerMessage.Define<long>(
        LogLevel.Information, new EventId(2101, "StartupMigrationAcquired"),
        "Acquired startup migration lock after waiting {ElapsedMilliseconds} ms");
    private static readonly Action<ILogger, string, Exception?> LogUnlockFailed = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(2102, "StartupMigrationUnlockFailed"),
        "Releasing the startup migration lock failed ({ExceptionType}); closing the session releases it");
    private const string TimeoutMessage = "Timed out waiting for the startup migration lock. Check the migration holder and StartupMigrations:LockTimeoutSeconds.";

    public static async Task<StartupMigrationLock> AcquireAsync(string connectionString, TimeSpan timeout, ILogger logger)
    {
        // Do not borrow a context's connection: EF closes/reopens it across migration transactions.
        // No pooling/multiplexing: disposal physically ends this session even if reset-on-close is disabled.
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Multiplexing = false };
        using var deadline = new CancellationTokenSource(timeout);
        var clock = Stopwatch.StartNew();
        var waiting = false;
        try
        {
            while (true)
            {
                // The contexts retry transient failures (EnableRetryOnFailure); the lock connection must not be
                // less tolerant, or a brief "too many clients" while sibling instances boot would abort startup.
                var connection = new NpgsqlConnection(settings.ConnectionString);
                try
                {
                    await connection.OpenAsync(deadline.Token);
                    await using var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({Key})", connection);
                    if ((bool)(await command.ExecuteScalarAsync(deadline.Token))!)
                    {
                        if (waiting)
                            LogAcquired(logger, clock.ElapsedMilliseconds, null);
                        return new StartupMigrationLock(connection, logger);
                    }
                }
                catch (NpgsqlException ex) when (ex.IsTransient && !deadline.IsCancellationRequested)
                {
                    // Fall through to retry with a fresh connection.
                }
                catch
                {
                    await connection.DisposeAsync();
                    throw;
                }

                // Lock held elsewhere, or a transient failure: end this session and try again shortly.
                await connection.DisposeAsync();
                if (!waiting)
                {
                    LogWaiting(logger, null);
                    waiting = true;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new InvalidOperationException(TimeoutMessage);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var command = new NpgsqlCommand($"SELECT pg_advisory_unlock({Key})", connection);
            await command.ExecuteScalarAsync();
        }
        catch (Exception ex)
        {
            // Never let a failed unlock replace the real startup outcome: closing the session releases the lock.
            LogUnlockFailed(logger, ex.GetType().Name, null);
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }
}
