namespace ModularMonolith.Modules.Notifications.Application;

/// <summary>Composes both email alternatives from a named pair of embedded templates.</summary>
public interface IEmailComposer
{
    EmailMessage Compose<TModel>(string templateName, string to, string subject, TModel model)
        where TModel : class;
}
