#if (IncludePdf)
using System.Reflection;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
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
    }

    [Fact]
    public void FilesContext_MustParticipateInOutbox()
    {
        typeof(IOutboxContext).IsAssignableFrom(typeof(FilesModuleDbContext)).Should().BeTrue();
    }
}
#endif
