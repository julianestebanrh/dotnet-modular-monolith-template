using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Fluid;
using Fluid.Values;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Templating;

internal sealed class FluidTemplateRenderer : ITemplateRenderer
{
    // Escapes markup characters only; accented and non-Latin letters stay readable instead of becoming numeric entities.
    private static readonly HtmlEncoder UnicodeHtmlEncoder = HtmlEncoder.Create(UnicodeRanges.All);

    private readonly FluidParser _parser = CreateParser();
    private readonly ConcurrentDictionary<string, CachedTemplate> _templates = new(StringComparer.Ordinal);
    private readonly HashSet<Type> _modelTypes = [];
    private readonly TemplateOptions _options;

    public FluidTemplateRenderer(IOptions<TemplateRendererOptions> options, IEnumerable<ITemplateModelRegistration> registrations)
    {
        var registered = registrations.ToList();
        foreach (var registration in registered)
        {
            _modelTypes.Add(registration.ModelType);
        }

        // Fluid 3 options are immutable: member access is configured through the builder, and only the members that
        // each registered model type exposes are reachable from a template.
        _options = new TemplateOptionsBuilder()
            .WithMemberAccessStrategy(() => new AllowListMemberAccessStrategy())
            .WithMaxSteps(options.Value.MaxSteps)
            .WithMaxRecursion(options.Value.MaxRecursion)
            .WithStrictVariables()
            .WithModelNamesComparer(StringComparer.Ordinal)
            .ConfigureMemberAccess(strategy =>
            {
                foreach (var registration in registered)
                {
                    registration.Register(strategy);
                }
            })
            .Build();
    }

    public string Render<TModel>(string templateKey, string templateSource, TemplateFormat format, TModel model)
        where TModel : class
    {
        ArgumentNullException.ThrowIfNull(model);
        var modelType = model.GetType();
        if (!_modelTypes.Contains(modelType))
        {
            throw new TemplateRenderException(templateKey, modelType);
        }

        try
        {
            var cached = _templates.GetOrAdd(templateKey, _ => new CachedTemplate(templateSource,
                new Lazy<IFluidTemplate>(() => Parse(templateSource), LazyThreadSafetyMode.ExecutionAndPublication)));
            if (!string.Equals(cached.Source, templateSource, StringComparison.Ordinal))
            {
                throw new TemplateRenderException(templateKey, modelType);
            }

            var template = cached.Template.Value;
            var context = new TemplateContext(_options);
            context.SetValue("Model", FluidValue.Create(model, _options));
            TextEncoder encoder = format switch
            {
                TemplateFormat.Html => UnicodeHtmlEncoder,
                TemplateFormat.Text => NullEncoder.Default,
                _ => throw new ArgumentOutOfRangeException(nameof(format))
            };
            return template.Render(context, encoder);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Parser diagnostics, getters, and filters may contain private data; never retain them.
            throw new TemplateRenderException(templateKey, modelType);
        }
    }

    private sealed record CachedTemplate(string Source, Lazy<IFluidTemplate> Template);

    private IFluidTemplate Parse(string source)
    {
        if (!_parser.TryParse(source, out var template, out _))
        {
            throw new InvalidOperationException();
        }

        return template;
    }

    private static FluidParser CreateParser()
    {
        var parser = new FluidParser();
        parser.RegisteredTags.Remove("include");
        parser.RegisteredTags.Remove("render");
        return parser;
    }
}
