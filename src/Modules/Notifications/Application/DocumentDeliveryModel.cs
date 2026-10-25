namespace ModularMonolith.Modules.Notifications.Application;

public sealed record DocumentDeliveryModel(
    string RecipientName,
    string Message,
    IReadOnlyList<string> FileNames,
    string DownloadUrl,
    bool Attached);
