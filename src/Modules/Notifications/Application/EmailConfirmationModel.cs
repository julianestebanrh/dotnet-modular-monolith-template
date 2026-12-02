namespace ModularMonolith.Modules.Notifications.Application;

public sealed record EmailConfirmationModel(string UserName, string ConfirmationLink);
