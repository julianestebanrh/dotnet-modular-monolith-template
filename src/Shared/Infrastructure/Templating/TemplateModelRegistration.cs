using System.Linq.Expressions;
using System.Reflection;
using Fluid;
using Fluid.Values;

namespace ModularMonolith.Shared.Infrastructure.Templating;

internal interface ITemplateModelRegistration
{
    Type ModelType { get; }
    void Register(MemberAccessStrategy strategy);
}

/// <summary>
/// Exposes the public instance properties of <typeparamref name="TModel"/> to templates, by exact (case-sensitive)
/// name. Nothing else is reachable: a type that is not registered here, including a nested property type, exposes no
/// members, and a template that reads one fails instead of leaking its values.
/// </summary>
internal sealed class TemplateModelRegistration<TModel> : ITemplateModelRegistration
    where TModel : class
{
    public Type ModelType => typeof(TModel);

    public void Register(MemberAccessStrategy strategy)
    {
        foreach (var property in typeof(TModel).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetMethod is null || property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            strategy.Register(typeof(TModel), property.Name, new PropertyAccessor(CreateGetter(property)));
        }
    }

    // A compiled delegate rather than PropertyInfo.GetValue: reflection wraps a getter's exception in
    // TargetInvocationException, which would turn a cancellation into an ordinary render failure.
    private static Func<object, object?> CreateGetter(PropertyInfo property)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var read = Expression.Property(Expression.Convert(instance, typeof(TModel)), property);
        return Expression.Lambda<Func<object, object?>>(Expression.Convert(read, typeof(object)), instance).Compile();
    }

    private sealed class PropertyAccessor(Func<object, object?> getter) : MemberAccessor
    {
        public override ValueTask<FluidValue?> GetAsync(object obj, string name, TemplateContext context) =>
            CreateValueTask(getter(obj), context);
    }
}
