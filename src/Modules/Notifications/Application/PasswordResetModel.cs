namespace ModularMonolith.Modules.Notifications.Application;

public sealed record PasswordResetModel(string UserName, string ResetLink);
