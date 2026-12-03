using System.Reflection;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class ModuleBoundaryTests
{
    private static readonly string InfrastructureNamespace = "ModularMonolith.Shared.Infrastructure";
    private static readonly string ApplicationNamespace = "ModularMonolith.Shared.Application";

    // Every module that exists in the solution. A new module must be added here; the completeness test
    // below fails when a directory under src/Modules is missing from this list.
    private static readonly (string Name, Assembly Assembly)[] ModuleAssemblies =
    [
        ("Identity", typeof(Modules.Identity.AssemblyReference).Assembly),
        ("Notifications", typeof(Modules.Notifications.AssemblyReference).Assembly),
        ("Administration", typeof(Modules.Administration.AssemblyReference).Assembly),
#if (SampleEnabled)
        ("Certificates", typeof(Modules.Certificates.AssemblyReference).Assembly),
#endif
#if (IncludePdf)
        ("Files", typeof(Modules.Files.AssemblyReference).Assembly),
#endif
#if (ExampleModule)
        ("Example", typeof(Modules.Example.AssemblyReference).Assembly),
#endif
    ];

    // ── Cross-module dependency rules ──────────────────────────────────────────

    /// <summary>Every ordered (source, target) pair of distinct modules.</summary>
    public static TheoryData<string, string> ModulePairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var source in ModuleAssemblies)
            foreach (var target in ModuleAssemblies.Where(m => m.Name != source.Name))
                data.Add(source.Name, target.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(ModulePairs))]
    public void Module_ShouldNotReferenceAnotherModule(string source, string target)
    {
        var assembly = ModuleAssemblies.Single(m => m.Name == source).Assembly;

        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOn($"ModularMonolith.Modules.{target}")
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"{source} references {target}: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void ModuleList_CoversEveryModuleDirectory()
    {
        var modulesDirectory = FindModulesDirectory();
        if (modulesDirectory is null)
            return; // Source is not present (e.g. published artifacts).

        var onDisk = Directory.GetDirectories(modulesDirectory).Select(Path.GetFileName).Order();
        var listed = ModuleAssemblies.Select(m => m.Name).Order();

        onDisk.Should().Equal(listed,
            "a module missing from ModuleAssemblies would escape every cross-module boundary rule");
    }

    // ── Administration isolation rules ────────────────────────────────────────

    [Fact]
    public void AdministrationModule_ShouldNotReferenceInfrastructure()
    {
        var result = Types.InAssembly(typeof(Modules.Administration.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(InfrastructureNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Administration references Infrastructure: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    // ── Domain purity rules ────────────────────────────────────────────────────

    [Fact]
    public void Domain_ShouldNotDependOnInfrastructure()
    {
        var result = Types.InAssembly(typeof(Shared.Domain.Entity<>).Assembly)
            .ShouldNot()
            .HaveDependencyOn(InfrastructureNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Domain references Infrastructure: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Domain_ShouldNotDependOnApplication()
    {
        var result = Types.InAssembly(typeof(Shared.Domain.Entity<>).Assembly)
            .ShouldNot()
            .HaveDependencyOn(ApplicationNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Domain references Application: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    private static string? FindModulesDirectory()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModularMonolith.slnx")))
                return Path.Combine(dir.FullName, "src", "Modules");
            dir = dir.Parent;
        }
        return null;
    }
}
