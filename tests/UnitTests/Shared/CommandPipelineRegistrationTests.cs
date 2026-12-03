using ErrorOr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Ports;
using NSubstitute;

namespace ModularMonolith.UnitTests.Shared;

internal sealed record PipelineRegistrationCommand : ICommand<string>;

internal sealed class PipelineRegistrationHandler : ICommandHandler<PipelineRegistrationCommand, string>
{
    public Task<ErrorOr<string>> Handle(PipelineRegistrationCommand command, CancellationToken ct) =>
        Task.FromResult<ErrorOr<string>>("ok");
}

public sealed class CommandPipelineRegistrationTests
{
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCommandHandler<PipelineRegistrationCommand, string, PipelineRegistrationHandler>();
        return services;
    }

    [Fact]
    public void ResolvingACommandHandler_WithoutAnAuditService_FailsInsteadOfSilentlySkippingAudit()
    {
        using var provider = Services().BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<ICommandHandler<PipelineRegistrationCommand, string>>();

        resolve.Should().Throw<InvalidOperationException>().WithMessage("*IAuditLogService*");
    }

    [Fact]
    public void ResolvingACommandHandler_WithAnAuditService_Succeeds()
    {
        var services = Services();
        services.AddSingleton(Substitute.For<IAuditLogService>());
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<ICommandHandler<PipelineRegistrationCommand, string>>().Should().NotBeNull();
    }
}
