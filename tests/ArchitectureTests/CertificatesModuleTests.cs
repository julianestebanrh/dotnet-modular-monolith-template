using System.Reflection;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class CertificatesModuleTests
{
    private static readonly Assembly CertificatesAssembly = typeof(Modules.Certificates.AssemblyReference).Assembly;
    private static readonly Assembly[] OtherModules =
    [
        typeof(Modules.Identity.AssemblyReference).Assembly,
        typeof(Modules.Notifications.AssemblyReference).Assembly,
        typeof(Modules.Administration.AssemblyReference).Assembly,
#if (IncludePdf)
        typeof(Modules.Files.AssemblyReference).Assembly,
#endif
#if (ExampleModule)
        typeof(Modules.Example.AssemblyReference).Assembly,
#endif
    ];

    [Fact]
    public void CertificatesMustNotReferenceOtherModules()
    {
        foreach (var module in OtherModules)
        {
            var result = Types.InAssembly(CertificatesAssembly).ShouldNot()
                .HaveDependencyOn(module.GetName().Name!).GetResult();
            Assert.True(result.IsSuccessful,
                $"Certificates references {module.GetName().Name}: {string.Join(", ", result.FailingTypeNames ?? [])}");
            CertificatesAssembly.GetReferencedAssemblies().Should().NotContain(reference => reference.Name == module.GetName().Name);
        }
    }

    [Fact]
    public void OtherModulesMustNotReferenceCertificates()
    {
        var result = Types.InAssemblies(OtherModules).ShouldNot()
            .HaveDependencyOn("ModularMonolith.Modules.Certificates").GetResult();
        Assert.True(result.IsSuccessful, $"Modules reference Certificates: {string.Join(", ", result.FailingTypeNames ?? [])}");
        foreach (var module in OtherModules)
            module.GetReferencedAssemblies().Should().NotContain(reference => reference.Name == CertificatesAssembly.GetName().Name);
    }
}
