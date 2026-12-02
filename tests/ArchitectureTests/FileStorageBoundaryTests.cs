using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class FileStorageBoundaryTests
{
    [Theory]
    [InlineData("Amazon")]
    [InlineData("ModularMonolith.Shared.Infrastructure.Storage")]
    public void Modules_MustNotDependOnStorageImplementations(string dependency)
    {
        var assemblies = new[]
        {
            typeof(Modules.Identity.AssemblyReference).Assembly,
            typeof(Modules.Notifications.AssemblyReference).Assembly,
            typeof(Modules.Administration.AssemblyReference).Assembly,
#if (SampleEnabled)
            typeof(Modules.Certificates.AssemblyReference).Assembly,
#endif
#if (IncludePdf)
            typeof(Modules.Files.AssemblyReference).Assembly,
#endif
#if (ExampleModule)
            typeof(Modules.Example.AssemblyReference).Assembly,
#endif
        };
        var result = Types.InAssemblies(assemblies).ShouldNot().HaveDependencyOn(dependency).GetResult();
        Assert.True(result.IsSuccessful, $"Modules reference {dependency}: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Theory]
    [InlineData("LocalFileStorage")]
    [InlineData("S3CompatibleFileStorage")]
    public void Providers_MustBeInternalAndSealed(string name)
    {
        var type = typeof(FileStorageServiceExtensions).Assembly.GetType("ModularMonolith.Shared.Infrastructure.Storage." + name, true)!;
        Assert.True(type.IsNotPublic);
        Assert.True(type.IsSealed);
    }

    [Fact]
    public void Port_MustNotDependOnAmazonOrInfrastructure()
    {
        var result = Types.InAssembly(typeof(IFileStorage).Assembly).ShouldNot()
            .HaveDependencyOnAny("Amazon", "ModularMonolith.Shared.Infrastructure").GetResult();
        Assert.True(result.IsSuccessful);
        Assert.Equal(typeof(IFileStorage).Assembly, typeof(FileStorageException).Assembly);
        Assert.Equal(typeof(IFileStorage).Namespace, typeof(FileStorageException).Namespace);
    }
}
