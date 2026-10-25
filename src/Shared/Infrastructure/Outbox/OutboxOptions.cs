namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>Write-side rollout settings; readers always support encrypted and legacy payloads.</summary>
public sealed class OutboxOptions
{
    public bool EncryptSensitiveFields { get; set; } = true;
}
