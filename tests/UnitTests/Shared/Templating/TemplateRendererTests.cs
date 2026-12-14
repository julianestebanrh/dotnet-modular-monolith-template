using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Templating;

namespace ModularMonolith.UnitTests.Shared.Templating;

public sealed class TemplateRendererTests
{
    private const string ModelValue = "<script>alert('private-model-value')</script>";
    private const string TemplateKey = "sample";

    [Theory]
    [InlineData(TemplateFormat.Html, "&lt;script&gt;alert(&#x27;private-model-value&#x27;)&lt;/script&gt;")]
    [InlineData(TemplateFormat.Text, ModelValue)]
    public void Render_WithRegisteredModel_UsesFormatEncoder(TemplateFormat format, string expected)
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(TemplateKey, "{{ Model.UserName }}", format, new SampleModel(ModelValue));

        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("Julián Muñoz")]
    [InlineData("Zoë Müller-Åström")]
    [InlineData("山田太郎")]
    public void Render_HtmlWithAccentedName_KeepsCharactersWithoutNumericEntities(string name)
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(TemplateKey, "{{ Model.UserName }}", TemplateFormat.Html, new SampleModel(name));

        result.Should().Be(name);
    }

    [Fact]
    public void Render_HtmlWithMarkupNextToAccents_StillEscapesMarkup()
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(
            TemplateKey, "{{ Model.UserName }}", TemplateFormat.Html, new SampleModel("Julián <script>\"x\"&</script>"));

        result.Should().Be("Julián &lt;script&gt;&quot;x&quot;&amp;&lt;/script&gt;");
    }

    [Fact]
    public void Render_WithUnregisteredModel_ThrowsSafeException()
    {
        using var provider = new ServiceCollection().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, "{{ Model.UserName }}", TemplateFormat.Text, new SampleModel(ModelValue));

        AssertSafeFailure(act);
    }

    [Theory]
    [InlineData("{% include 'x' %}")]
    [InlineData("{% render 'x' %}")]
    [InlineData("{% if false %}{% include 'x' %}{% endif %}")]
    [InlineData("{% if false %}{% render 'x' %}{% endif %}")]
    [InlineData("{% if %}")]
    [InlineData("{% for i in (1..100000) %}{{ Model.UserName }}{% endfor %}")]
    [InlineData("{{ Missing }}")]
    [InlineData("{{ Model.Missing }}")]
    [InlineData("{{ Model.Nope }}")]
    [InlineData("{{ Model.userName }}")]
    [InlineData("{% if Missing %}yes{% endif %}")]
    public void Render_WithInvalidOrUnboundedTemplate_ThrowsSafeException(string source)
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, source, TemplateFormat.Text, new SampleModel(ModelValue));

        AssertSafeFailure(act);
        renderer.Render("valid", "{{ Model.UserName }}", TemplateFormat.Text, new SampleModel("still works"))
            .Should().Be("still works");
    }

    [Fact]
    public void Render_WhenPropertyGetterThrows_DoesNotExposeOriginalException()
    {
        using var provider = new ServiceCollection().AddTemplateModel<ThrowingModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, "{{ Model.UserName }}", TemplateFormat.Text, new ThrowingModel(ModelValue));

        var exception = act.Should().Throw<TemplateRenderException>().Which;
        exception.ToString().Should().NotContain(ModelValue);
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void Render_WithSameKeyAndSource_RendersCurrentModelWithRequestedEncoder()
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();
        const string source = "{{ Model.UserName }}";

        renderer.Render(TemplateKey, source, TemplateFormat.Text, new SampleModel(ModelValue)).Should().Be(ModelValue);
        renderer.Render(TemplateKey, source, TemplateFormat.Html, new SampleModel("<second>"))
            .Should().Be("&lt;second&gt;");
    }

    [Fact]
    public void Render_WithSameKeyButDifferentSource_ThrowsSafeExceptionAndPreservesCachedTemplate()
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();
        const string source = "{{ Model.UserName }}";
        const string changedSource = "private-template-source {{ Model.UserName }}";
        renderer.Render(TemplateKey, source, TemplateFormat.Text, new SampleModel("first")).Should().Be("first");

        var act = () => renderer.Render(TemplateKey, changedSource, TemplateFormat.Text, new SampleModel(ModelValue));

        AssertSafeFailure(act);
        act.Should().Throw<TemplateRenderException>().Which.ToString().Should().NotContain("private-template-source");
        renderer.Render(TemplateKey, source, TemplateFormat.Text, new SampleModel("still works"))
            .Should().Be("still works");
        renderer.Render("different-key", changedSource, TemplateFormat.Text, new SampleModel("second"))
            .Should().Be("private-template-source second");
    }

    [Fact]
    public void Render_WhenPropertyGetterCancels_PropagatesCancellation()
    {
        using var provider = new ServiceCollection().AddTemplateModel<CancelingModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => renderer.Render(TemplateKey, "{{ Model.UserName }}", TemplateFormat.Text,
            new CancelingModel(cancellation.Token));

        act.Should().Throw<OperationCanceledException>().Which.CancellationToken.Should().Be(cancellation.Token);
    }

    [Fact]
    public void Render_WithInvalidFormat_StillThrowsSafeException()
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, "{{ Model.UserName }}", (TemplateFormat)(-1), new SampleModel(ModelValue));

        AssertSafeFailure(act);
    }

    [Fact]
    public async Task Render_WithConcurrentCalls_ReusesTemplateWithoutSharingModelOrEncoder()
    {
        using var provider = CreateProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();
        const string source = "{{ Model.UserName }}";

        var results = await Task.WhenAll(
            Task.Run(() => renderer.Render(TemplateKey, source, TemplateFormat.Html, new SampleModel("<first>"))),
            Task.Run(() => renderer.Render(TemplateKey, source, TemplateFormat.Text, new SampleModel("<second>"))));

        results.Should().Equal("&lt;first&gt;", "<second>");
        renderer.Render(TemplateKey, source, TemplateFormat.Text, new SampleModel("third")).Should().Be("third");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddTemplateModel_InEitherRegistrationOrder_IsIdempotent(bool modelFirst)
    {
        var services = new ServiceCollection();
        if (modelFirst)
        {
            services.AddTemplateModel<SampleModel>();
        }

        services.AddTemplateRendering().AddTemplateRendering();
        services.AddTemplateModel<SampleModel>();
        var registrationCount = services.Count;
        services.AddTemplateModel<SampleModel>();
        services.Should().HaveCount(registrationCount);
        using var provider = services.BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        provider.GetServices<ITemplateRenderer>().Should().ContainSingle().Which.Should().BeSameAs(renderer);
        renderer.Render(TemplateKey, "{{ Model.UserName }}", TemplateFormat.Text, new SampleModel("Ada"))
            .Should().Be("Ada");
    }

    [Fact]
    public void AddTemplateRendering_WhenRepeated_DoesNotDuplicateRegistrations()
    {
        var services = new ServiceCollection().AddTemplateRendering();
        var registrationCount = services.Count;

        services.AddTemplateRendering();

        services.Should().HaveCount(registrationCount);
    }

    [Fact]
    public void Render_WithConfiguredStepLimit_AppliesOptions()
    {
        var services = new ServiceCollection().AddTemplateRendering().AddTemplateModel<SampleModel>();
        services.Configure<TemplateRendererOptions>(options => options.MaxSteps = 5);
        using var provider = services.BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, "{% for i in (1..20) %}x{% endfor %}", TemplateFormat.Text, new SampleModel(ModelValue));

        AssertSafeFailure(act);
    }

    [Fact]
    public void AddTemplateRendering_WithConfiguration_BindsExecutionLimits()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Templating:MaxSteps"] = "5",
                ["Templating:MaxRecursion"] = "3",
            })
            .Build();
        using var provider = new ServiceCollection().AddTemplateRendering(configuration).BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<TemplateRendererOptions>>().Value;

        options.MaxSteps.Should().Be(5);
        options.MaxRecursion.Should().Be(3);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10_000, 0)]
    public void AddTemplateRendering_WithUnboundedLimits_RejectsOptions(int maxSteps, int maxRecursion)
    {
        var services = new ServiceCollection().AddTemplateRendering();
        services.Configure<TemplateRendererOptions>(options =>
        {
            options.MaxSteps = maxSteps;
            options.MaxRecursion = maxRecursion;
        });
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<ITemplateRenderer>();

        act.Should().Throw<OptionsValidationException>()
            .Which.Failures.Should().Equal("Template execution limits must be positive.");
    }

    [Fact]
    public void TemplateRendererOptions_ByDefault_HaveBoundedExecutionLimits()
    {
        var options = new TemplateRendererOptions();

        options.MaxSteps.Should().Be(10_000);
        options.MaxRecursion.Should().Be(10);
    }

    [Fact]
    public void Render_WithNestedUnregisteredType_DoesNotExposeItsMembers()
    {
        using var provider = new ServiceCollection().AddTemplateModel<ParentModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, "{{ Model.Child.UserName }}", TemplateFormat.Text,
            new ParentModel(new SampleModel(ModelValue)));

        act.Should().Throw<TemplateRenderException>().Which.ToString().Should().NotContain(ModelValue);
    }

    [Theory]
    [InlineData("{{ Model.Child.UserName }}")]
    [InlineData("{{ Model.Child.Number }}")]
    [InlineData("{{ Model['Child']['UserName'] }}")]
    [InlineData("{{ Model.Name.Length }}")]
    [InlineData("{{ Model.When.Year }}")]
    [InlineData("{{ Model.GetType }}")]
    [InlineData("{{ Model.ToString }}")]
    [InlineData("{{ Model.GetHashCode }}")]
    [InlineData("{{ Model.name }}")]
    [InlineData("{{ Model.NAME }}")]
    public void Render_WithMembersOutsideTheRegisteredModel_ThrowsSafeException(string source)
    {
        using var provider = new ServiceCollection().AddTemplateModel<NestedModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, source, TemplateFormat.Text,
            new NestedModel(new Leaf(ModelValue, 7), "ok", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));

        var exception = act.Should().Throw<TemplateRenderException>().Which;
        exception.ToString().Should().NotContain(ModelValue);
        exception.InnerException.Should().BeNull();
    }

    [Theory]
    [InlineData("{{ Model | json }}")]
    [InlineData("{{ Model.Child | json }}")]
    public void Render_WithJsonFilter_DoesNotSerializeMembersOfUnregisteredNestedTypes(string source)
    {
        // Fluid 3's default member access reflects over any object it meets, so a registered model holding a nested
        // object would leak every public property of that object through the json filter.
        using var provider = new ServiceCollection().AddTemplateModel<NestedModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(TemplateKey, source, TemplateFormat.Text,
            new NestedModel(new Leaf(ModelValue, 7), "ok", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));

        result.Should().NotContain(ModelValue).And.NotContain("UserName");
    }

    [Fact]
    public void Render_IteratingAnUnregisteredNestedObject_YieldsNothing()
    {
        using var provider = new ServiceCollection().AddTemplateModel<NestedModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(TemplateKey, "{% for i in Model.Child %}{{ i }}{% endfor %}", TemplateFormat.Text,
            new NestedModel(new Leaf(ModelValue, 7), "ok", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));

        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_WithPublicField_DoesNotExposeIt()
    {
        // Only public properties are registered. Fluid 2 also exposed public fields; Fluid 3 with the allow-list does not.
        using var provider = new ServiceCollection().AddTemplateModel<FieldModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var act = () => renderer.Render(TemplateKey, "{{ Model.Field }}", TemplateFormat.Text, new FieldModel());

        act.Should().Throw<TemplateRenderException>().Which.ToString().Should().NotContain(ModelValue);
        renderer.Render(TemplateKey + "-property", "{{ Model.Property }}", TemplateFormat.Text, new FieldModel()).Should().Be("ok");
    }

    [Fact]
    public void Render_WithUnformattedDate_UsesTheFluid3DefaultFormat()
    {
        // Pins an upgrade difference: Fluid 2 printed 2026-01-02 03:04:05Z. Templates that need a stable layout
        // should use the date filter.
        using var provider = new ServiceCollection().AddTemplateModel<NestedModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(TemplateKey, "{{ Model.When }}", TemplateFormat.Text,
            new NestedModel(new Leaf(ModelValue, 7), "ok", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));

        result.Should().Be("2026-01-02 03:04:05 UTC");
    }

    [Fact]
    public void Render_WithRegisteredModel_ExposesItsPublicPropertiesByExactName()
    {
        using var provider = new ServiceCollection().AddTemplateModel<NestedModel>().AddTemplateRendering().BuildServiceProvider();
        var renderer = provider.GetRequiredService<ITemplateRenderer>();

        var result = renderer.Render(TemplateKey, "{{ Model.Name }}|{{ Model.When | date: '%Y' }}", TemplateFormat.Text,
            new NestedModel(new Leaf(ModelValue, 7), "ok", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));

        result.Should().Be("ok|2026");
    }

    private static ServiceProvider CreateProvider() => new ServiceCollection()
        .AddTemplateModel<SampleModel>()
        .AddTemplateRendering()
        .BuildServiceProvider();

    private static void AssertSafeFailure(Func<string> act)
    {
        var exception = act.Should().Throw<TemplateRenderException>().Which;
        exception.Message.Should().Be($"Failed to render template '{TemplateKey}' for model '{nameof(SampleModel)}'.");
        exception.ToString().Should().NotContain(ModelValue);
        exception.InnerException.Should().BeNull();
    }

    public sealed record SampleModel(string UserName);
    public sealed record ParentModel(SampleModel Child);
    public sealed record Leaf(string UserName, int Number);
    public sealed record NestedModel(Leaf Child, string Name, DateTime When);

    public sealed class FieldModel
    {
#pragma warning disable CA1051 // Intentional: the test checks that a public field is not exposed to templates.
        public string Field = ModelValue;
#pragma warning restore CA1051

        public string Property { get; } = "ok";
    }

    public sealed record CancelingModel(CancellationToken CancellationToken)
    {
        public string UserName => throw new OperationCanceledException(CancellationToken);
    }

    public sealed record ThrowingModel(string Value)
    {
        public string UserName => throw new InvalidOperationException(Value);
    }
}
