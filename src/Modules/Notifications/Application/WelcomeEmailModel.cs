namespace ModularMonolith.Modules.Notifications.Application;

public sealed record WelcomeEmailModel(string AppName, string UserName, string ConfirmationLink);
