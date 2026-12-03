using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.IntegrationTests.Production;

[Collection("Integration")]
public sealed class RecurringJobIsolationTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Registration_TargetsTheHostsOwnStorage_EvenWhenAnotherHostConfiguredHangfireLater()
    {
        // JobStorage.Current is process-wide: a second host built in the same process repoints it. The static
        // RecurringJob.AddOrUpdate would then write this host's jobs into the other host's database.
        var services = fixture.Factory.Services;
        var manager = services.GetRequiredService<IRecurringJobManager>();
        manager.RemoveIfExists("cleanup-inbox-messages");

        var connection = await fixture.CreateRehearsalDatabaseAsync();
        await using var other = fixture.CreateRehearsalFactory(connection);
        _ = other.Services;

        OutboxServiceExtensions.RegisterOutboxRecurringJobs(manager);

        using var own = services.GetRequiredService<JobStorage>().GetConnection();
        own.GetRecurringJobs().Should().Contain(job => job.Id == "cleanup-inbox-messages");
    }
}
