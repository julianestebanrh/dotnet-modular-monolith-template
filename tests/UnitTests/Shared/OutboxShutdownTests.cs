using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Infrastructure.Outbox;
using NSubstitute;

namespace ModularMonolith.UnitTests.Shared;

public sealed class OutboxShutdownTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCancelledToken_DoesNotEvenOpenAJobScope(bool legacySignature)
    {
        using var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        var scopes = Substitute.For<IServiceScopeFactory>();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(shutdown.Token);
        // Protector and metrics cannot be used before checking cancellation.
        var job = new ProcessOutboxMessagesJob(scopes, Substitute.For<ILogger<ProcessOutboxMessagesJob>>(),
            null!, null!, TimeProvider.System, lifetime);

        if (legacySignature)
            await job.Execute();
        else
            await job.Execute(shutdown.Token);

        scopes.DidNotReceive().CreateScope();
    }
}
