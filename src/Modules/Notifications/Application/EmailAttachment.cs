namespace ModularMonolith.Modules.Notifications.Application;

public sealed record EmailAttachment(string FileName, string ContentType, byte[] Content);
