using System.Reflection;
using NetArchTest.Rules;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.ArchitectureTests;

public sealed class NamingConventionTests
{
    // All module assemblies for cross-cutting naming rules
    private static readonly Assembly[] ModuleAssemblies =
    [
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
    ];

    [Fact]
    public void Commands_ShouldEndWithCommand()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("Command")
                .And()
                .AreNotInterfaces()
                .Should()
                .ImplementInterface(typeof(ICommand<>))
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] Commands not implementing ICommand<>: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void CommandHandlers_ShouldEndWithHandler_AndBeInternalSealed()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("CommandHandler")
                .And()
                .AreNotInterfaces()
                .Should()
                .BeSealed()
                .And()
                .NotBePublic()
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] CommandHandlers not sealed+internal: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void Queries_ShouldEndWithQuery()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("Query")
                .And()
                .AreNotInterfaces()
                .Should()
                .ImplementInterface(typeof(IQuery<>))
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] Queries not implementing IQuery<>: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void QueryHandlers_ShouldEndWithHandler_AndBeInternalSealed()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("QueryHandler")
                .And()
                .AreNotInterfaces()
                .Should()
                .BeSealed()
                .And()
                .NotBePublic()
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] QueryHandlers not sealed+internal: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void Validators_ShouldEndWithValidator()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("Validator")
                .And()
                .AreNotInterfaces()
                .And()
                .AreNotAbstract()
                .Should()
                .BeSealed()
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] Validators not sealed: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void Endpoints_ShouldEndWithEndpoint_AndBeSealed()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("Endpoint")
                .And()
                .AreNotInterfaces()
                .Should()
                .BeSealed()
                .And()
                .ImplementInterface(typeof(IEndpoint))
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] Endpoints not sealed or not implementing IEndpoint: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void DomainEvents_ShouldEndWithEvent()
    {
        var allAssemblies = ModuleAssemblies
            .Append(typeof(Shared.Domain.Entity<>).Assembly)
            .Append(typeof(Shared.Application.Abstractions.ICommand<>).Assembly);

        foreach (var assembly in allAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .HaveNameEndingWith("DomainEvent")
                .And()
                .AreNotInterfaces()
                .Should()
                .ImplementInterface(typeof(IDomainEvent))
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] DomainEvent types not implementing IDomainEvent: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }
}
