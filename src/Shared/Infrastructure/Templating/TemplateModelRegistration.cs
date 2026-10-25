using Fluid;

namespace ModularMonolith.Shared.Infrastructure.Templating;

internal interface ITemplateModelRegistration
{
    Type ModelType { get; }
    void Register(MemberAccessStrategy strategy);
}

internal sealed class TemplateModelRegistration<TModel> : ITemplateModelRegistration
    where TModel : class
{
    public Type ModelType => typeof(TModel);

    public void Register(MemberAccessStrategy strategy) => strategy.Register<TModel>();
}
