using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class TemplateBoundaryTests
{
    [Fact]
    public void Modules_ShouldNotDependOnFluid()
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

        var result = Types.InAssemblies(assemblies)
            .ShouldNot()
            .HaveDependencyOn("Fluid")
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Modules reference Fluid: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Theory]
    [InlineData(typeof(Modules.Notifications.Infrastructure.EmailComposer))]
    [InlineData(typeof(Modules.Notifications.Infrastructure.MimeEmailSender))]
    [InlineData(typeof(Modules.Notifications.Infrastructure.MimeMessageFactory))]
    [InlineData(typeof(Modules.Notifications.Infrastructure.SmtpSettingsValidator))]
    [InlineData(typeof(Modules.Notifications.Infrastructure.SmtpMimeMessageTransport))]
    public void NotificationInfrastructureImplementations_ShouldBeInternalAndSealed(Type type)
    {
        Assert.True(type.IsNotPublic, $"{type.Name} must be internal.");
        Assert.True(type.IsSealed, $"{type.Name} must be sealed.");
    }

    [Fact]
    public void MimeTransportInterface_ShouldBeInternal()
    {
        Assert.True(typeof(Modules.Notifications.Infrastructure.IMimeMessageTransport).IsNotPublic);
    }

    [Fact]
    public void TemplateRenderException_ShouldBelongToApplicationPortAssemblyAndNamespace()
    {
        Assert.Equal(typeof(ITemplateRenderer).Assembly, typeof(TemplateRenderException).Assembly);
        Assert.Equal(typeof(ITemplateRenderer).Namespace, typeof(TemplateRenderException).Namespace);
    }

    [Fact]
    public void ITemplateRenderer_MustResolveAsSingletonWithoutSharedInfrastructure()
    {
        var services = new ServiceCollection().AddTemplateRendering();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(ITemplateRenderer));
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        Assert.Same(provider.GetRequiredService<ITemplateRenderer>(), scope.ServiceProvider.GetRequiredService<ITemplateRenderer>());
    }
}
