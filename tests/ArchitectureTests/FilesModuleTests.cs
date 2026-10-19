#if (IncludePdf)
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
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
    public void FilesContext_MustParticipateInOutbox()
    {
        typeof(IOutboxContext).IsAssignableFrom(typeof(FilesModuleDbContext)).Should().BeTrue();
    }
}
#endif
