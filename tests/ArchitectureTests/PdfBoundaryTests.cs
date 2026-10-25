#if (IncludePdf)
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class PdfBoundaryTests
{
    [Fact]
    public void ModulesMustNotDependOnPdfImplementation()
    {
        var modules = new[]
        {
            typeof(Modules.Identity.AssemblyReference).Assembly,
            typeof(Modules.Notifications.AssemblyReference).Assembly,
            typeof(Modules.Administration.AssemblyReference).Assembly,
            typeof(Modules.Files.AssemblyReference).Assembly,
#if (SampleEnabled)
            typeof(Modules.Certificates.AssemblyReference).Assembly,
#endif
#if (ExampleModule)
            typeof(Modules.Example.AssemblyReference).Assembly,
#endif
        };
        var result = Types.InAssemblies(modules).ShouldNot()
            .HaveDependencyOnAny("ModularMonolith.Shared.Infrastructure.Pdf", "GotenbergPdfRenderer").GetResult();
        Assert.True(result.IsSuccessful, $"Modules reference PDF implementation: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void SharedInfrastructureMustNotReferenceHostResiliencePackages()
    {
        var references = typeof(PdfServiceExtensions).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference =>
            reference.Name is "Microsoft.Extensions.Http.Resilience" or "Microsoft.Extensions.Telemetry.Abstractions"
            || reference.Name!.StartsWith("Polly", StringComparison.Ordinal));
    }

    [Fact]
    public void RendererMustBeInternalAndSealed()
    {
        var type = typeof(PdfServiceExtensions).Assembly.GetType("ModularMonolith.Shared.Infrastructure.Pdf.GotenbergPdfRenderer", true)!;
        Assert.True(type.IsNotPublic);
        Assert.True(type.IsSealed);
        Assert.True(typeof(IPdfRenderer).IsAssignableFrom(type));
    }

    [Fact]
    public void PortMustLiveInSharedApplicationWithoutInfrastructureDependency()
    {
        var assembly = typeof(IPdfRenderer).Assembly;
        Assert.Equal("ModularMonolith.Shared.Application", assembly.GetName().Name);
        Assert.Equal("ModularMonolith.Shared.Application.Ports", typeof(IPdfRenderer).Namespace);
        Assert.Equal(assembly, typeof(PdfRenderRequest).Assembly);
        Assert.Equal(assembly, typeof(PdfRenderException).Assembly);
        var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOn("ModularMonolith.Shared.Infrastructure").GetResult();
        Assert.True(result.IsSuccessful);
    }
}
#endif
