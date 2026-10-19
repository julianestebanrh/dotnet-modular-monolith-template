#if (IncludePdf)
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Modules.Files.EventHandlers;
using ModularMonolith.Modules.Files.Jobs;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using Hangfire;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Outbox;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class FilesModuleTests
{
    private static readonly Assembly FilesAssembly = typeof(Modules.Files.AssemblyReference).Assembly;
    private static readonly Assembly[] OtherModules =
    [
        typeof(Modules.Identity.AssemblyReference).Assembly,
        typeof(Modules.Notifications.AssemblyReference).Assembly,
        typeof(Modules.Administration.AssemblyReference).Assembly,
#if (ExampleModule)
        typeof(Modules.Example.AssemblyReference).Assembly,
#endif
    ];

    [Fact]
    public void Files_ShouldNotReferenceAnyOtherModule()
    {
        foreach (var module in OtherModules)
        {
            var result = Types.InAssembly(FilesAssembly).ShouldNot()
                .HaveDependencyOn(module.GetName().Name!).GetResult();
            Assert.True(result.IsSuccessful,
                $"Files references {module.GetName().Name}: {string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void OtherModules_ShouldNotReferenceFiles()
    {
        var result = Types.InAssemblies(OtherModules).ShouldNot()
            .HaveDependencyOn("ModularMonolith.Modules.Files").GetResult();
        Assert.True(result.IsSuccessful, $"Modules reference Files: {string.Join(", ", result.FailingTypeNames ?? [])}");
        foreach (var module in OtherModules)
            module.GetReferencedAssemblies().Should().NotContain(reference => reference.Name == FilesAssembly.GetName().Name);
    }

    [Fact]
    public void FileAccessImplementation_MustBeInternalSealedAndScoped()
    {
        var implementation = FilesAssembly.GetTypes().Where(type => typeof(IFileAccess).IsAssignableFrom(type))
            .Should().ContainSingle().Subject;
        implementation.IsNotPublic.Should().BeTrue();
        implementation.IsSealed.Should().BeTrue();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local"
        }).Build();
        var registration = new ServiceCollection().AddFilesModule(config)
            .Where(descriptor => descriptor.ServiceType == typeof(IFileAccess)).Should().ContainSingle().Subject;
        registration.ImplementationType.Should().Be(implementation);
        registration.Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    [Fact]
    public void FileAccessContract_MustLiveInSharedApplication_WithoutModuleOrInfrastructureDependencies()
    {
        var portAssembly = typeof(IFileAccess).Assembly;
        portAssembly.GetName().Name.Should().Be("ModularMonolith.Shared.Application");
        typeof(IFileAccess).Namespace.Should().Be("ModularMonolith.Shared.Application.Ports");
        Assert.Equal(portAssembly, typeof(FileMetadata).Assembly);
        Assert.Equal(portAssembly, typeof(FileAccessStatus).Assembly);
        var result = Types.InAssembly(portAssembly).ShouldNot()
            .HaveDependencyOnAny("ModularMonolith.Modules", "ModularMonolith.Shared.Infrastructure").GetResult();
        Assert.True(result.IsSuccessful, $"Port leaks implementation types: {string.Join(", ", result.FailingTypeNames ?? [])}");
        portAssembly.GetReferencedAssemblies().Should().NotContain(reference => reference.Name!.StartsWith("ModularMonolith.Modules", StringComparison.Ordinal));
    }

    [Fact]
    public void GenerationHandler_MustBeSealedAndCarryStableInboxKey_AndBeScoped()
    {
        var type = typeof(FileGenerationRequestedEventHandler);
        type.IsSealed.Should().BeTrue();
        type.IsPublic.Should().BeTrue();
        type.Name.Should().EndWith("EventHandler");
        type.GetCustomAttribute<InboxHandlerKeyAttribute>()!.Key.Should().Be("files.generation-requested.handler");
        var services = new ServiceCollection().AddFilesModule(new ConfigurationBuilder().Build());
        var registration = services.Single(s => s.ServiceType == typeof(IEventHandler<FileGenerationRequestedEvent>));
        registration.ImplementationType.Should().Be(type);
        registration.Lifetime.Should().Be(ServiceLifetime.Scoped);
        type.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)
            .Should().NotContain(typeof(IPdfRenderer)).And.NotContain(typeof(IFileStorage));
    }

    [Fact]
    public void GenerationJob_MustBePublicSealedTransient_WithExplicitRetryPolicy()
    {
        var type = typeof(GenerateFileJob);
        type.IsPublic.Should().BeTrue();
        type.IsSealed.Should().BeTrue();
        type.Name.Should().EndWith("Job");
        var services = new ServiceCollection().AddFilesModule(new ConfigurationBuilder().Build());
        services.Single(s => s.ServiceType == type).Lifetime.Should().Be(ServiceLifetime.Transient);
        var retry = type.GetMethod("ExecuteAsync")!.GetCustomAttribute<AutomaticRetryAttribute>()!;
        retry.Attempts.Should().Be(3);
        retry.OnAttemptsExceeded.Should().Be(AttemptsExceededAction.Fail);
    }

    [Fact]
    public void FilesContext_MustParticipateInOutbox()
    {
        typeof(IOutboxContext).IsAssignableFrom(typeof(FilesModuleDbContext)).Should().BeTrue();
    }
}
#endif
