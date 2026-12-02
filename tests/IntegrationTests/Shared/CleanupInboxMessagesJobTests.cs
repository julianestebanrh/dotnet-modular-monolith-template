using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.IntegrationTests.Shared;

[Collection("Integration")]
public sealed class CleanupInboxMessagesJobTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Execute_DeletesOnlyMarkersOlderThanTheRetentionPeriod()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var oldId = Guid.NewGuid();
        var recentId = Guid.NewGuid();
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>();
            db.InboxMessages.AddRange(
                InboxMessage.Create(oldId, "tests.inbox-cleanup.handler", now.AddDays(-60)),
                InboxMessage.Create(recentId, "tests.inbox-cleanup.handler", now.AddDays(-1)));
            await db.SaveChangesAsync();
        }

        using (var scope = fixture.CreateScope())
            await scope.ServiceProvider.GetRequiredService<CleanupInboxMessagesJob>().Execute();

        using var verify = fixture.CreateScope();
        var rows = await verify.ServiceProvider.GetRequiredService<SharedAuditDbContext>()
            .InboxMessages.AsNoTracking().Where(m => m.MessageId == oldId || m.MessageId == recentId).ToListAsync();
        rows.Select(m => m.MessageId).Should().Equal(recentId);
    }
}
