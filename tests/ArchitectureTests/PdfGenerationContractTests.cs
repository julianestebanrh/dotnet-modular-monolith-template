#if (IncludePdf)
using System.Reflection;
using System.Runtime.CompilerServices;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

public sealed class PdfGenerationContractTests
{
    [Theory]
    [InlineData(typeof(FileGenerationRequestedEvent), "files.generation-requested", "OwnerModule,OwnerType,OwnerId,TemplateKey,IdempotencyKey")]
    [InlineData(typeof(FileReadyEvent), "files.file-ready", "FileId,OwnerModule,OwnerType,OwnerId,IdempotencyKey,ContentType,Size")]
    [InlineData(typeof(FileGenerationFailedEvent), "files.generation-failed", "FileId,OwnerModule,OwnerType,OwnerId,IdempotencyKey,Reason")]
    public void Events_AreImmutableDataOnlyRecords_WithStableAliasesAndReferenceOnlyPayload(Type type, string alias, string fields)
    {
        Assert.Equal(typeof(UserRegisteredEvent).Assembly, type.Assembly);
        type.Namespace.Should().Be("ModularMonolith.Shared.Contracts.Events");
        type.IsSealed.Should().BeTrue();
        type.GetMethod("<Clone>$").Should().NotBeNull();
        type.GetCustomAttribute<EventTypeNameAttribute>()!.Name.Should().Be(alias);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        properties.Select(p => p.Name).Should().BeEquivalentTo(fields.Split(','));
        foreach (var property in properties)
        {
            Assert.Contains(property.PropertyType, new[] { typeof(string), typeof(Guid), typeof(long) });
            property.SetMethod!.ReturnParameter.GetRequiredCustomModifiers().Should().Contain(typeof(IsExternalInit));
        }
        type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName && method.GetCustomAttribute<CompilerGeneratedAttribute>() is null)
            .Should().BeEmpty("Contracts events carry no custom behavior");
    }

    [Theory]
    [InlineData(typeof(IPdfTemplate))]
    [InlineData(typeof(IPdfModelProvider))]
    [InlineData(typeof(IPdfModelProvider<>))]
    [InlineData(typeof(PdfModelRequest))]
    public void OwnerPorts_LiveInSharedApplicationWithoutImplementationDependencies(Type type)
    {
        Assert.Equal(typeof(ITemplateRenderer).Assembly, type.Assembly);
        type.Namespace.Should().Be("ModularMonolith.Shared.Application.Ports");
        var result = Types.InAssembly(type.Assembly).ShouldNot()
            .HaveDependencyOnAny("ModularMonolith.Modules", "ModularMonolith.Shared.Infrastructure").GetResult();
        Assert.True(result.IsSuccessful, $"Port leaks implementation: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void OnlyFilesMayConsumeGenerationRequests_OtherModulesMayRaiseContractsEvents()
    {
        Assembly[] otherModules =
        [
            typeof(Modules.Identity.AssemblyReference).Assembly,
            typeof(Modules.Notifications.AssemblyReference).Assembly,
            typeof(Modules.Administration.AssemblyReference).Assembly,
#if (ExampleModule)
            typeof(Modules.Example.AssemblyReference).Assembly,
#endif
        ];
        // Do not ban dependencies on the event: producers must be able to construct it.
        // A closed IEventHandler interface, including one inherited through a base, identifies consumers.
        otherModules.SelectMany(a => a.GetTypes())
            .Where(type => typeof(IEventHandler<FileGenerationRequestedEvent>).IsAssignableFrom(type))
            .Should().BeEmpty("only Files may consume file generation requests");
    }
}
#endif
