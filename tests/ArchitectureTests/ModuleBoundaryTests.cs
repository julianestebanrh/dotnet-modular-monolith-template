using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class ModuleBoundaryTests
{
    private static readonly string IdentityNamespace = "ModularMonolith.Modules.Identity";
    private static readonly string ExampleNamespace = "ModularMonolith.Modules.Example";
    private static readonly string InfrastructureNamespace = "ModularMonolith.Shared.Infrastructure";
    private static readonly string ApplicationNamespace = "ModularMonolith.Shared.Application";
#if (ExampleModule)
    private static readonly string NotificationsNamespace = "ModularMonolith.Modules.Notifications";
#endif

    // ── Cross-module dependency rules ──────────────────────────────────────────

    [Fact]
    public void IdentityModule_ShouldNotReferenceExampleModule()
    {
        var result = Types.InAssembly(typeof(Modules.Identity.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(ExampleNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Identity references Example: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void NotificationsModule_ShouldNotReferenceIdentityModule()
    {
        var result = Types.InAssembly(typeof(Modules.Notifications.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(IdentityNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Notifications references Identity: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void NotificationsModule_ShouldNotReferenceExampleModule()
    {
        var result = Types.InAssembly(typeof(Modules.Notifications.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(ExampleNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Notifications references Example: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

#if (ExampleModule)
    [Fact]
    public void ExampleModule_ShouldNotReferenceIdentityModule()
    {
        var result = Types.InAssembly(typeof(Modules.Example.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(IdentityNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Example references Identity: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void ExampleModule_ShouldNotReferenceNotificationsModule()
    {
        var result = Types.InAssembly(typeof(Modules.Example.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(NotificationsNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Example references Notifications: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
#endif

    // ── Administration isolation rules ────────────────────────────────────────

    [Fact]
    public void AdministrationModule_ShouldNotReferenceIdentityModule()
    {
        var result = Types.InAssembly(typeof(Modules.Administration.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(IdentityNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Administration references Identity: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void AdministrationModule_ShouldNotReferenceExampleModule()
    {
        var result = Types.InAssembly(typeof(Modules.Administration.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOn(ExampleNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Administration references Example: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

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
}
