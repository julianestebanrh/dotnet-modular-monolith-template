namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Outbox settings bound from the "Outbox" configuration section and validated at startup.
/// Readers always support encrypted and legacy payloads whatever <see cref="EncryptSensitiveFields"/> says.
/// </summary>
public sealed class OutboxOptions
{
    /// <summary>Write-side rollout switch for credential-field encryption.</summary>
    public bool EncryptSensitiveFields { get; set; } = true;

    /// <summary>Messages claimed per module context and pass.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Failed attempts before a message is dead-lettered.</summary>
    public int MaxRetries { get; set; } = 10;

    /// <summary>
    /// Delay before the first retry; it doubles with each attempt (with ±20 % jitter) up to
    /// <see cref="RetryMaxDelaySeconds"/>. 0 retries on the next pass (tests only).
    /// </summary>
    public int RetryBaseDelaySeconds { get; set; } = 10;

    /// <summary>Upper bound of a single retry delay.</summary>
    public int RetryMaxDelaySeconds { get; set; } = 900;

    /// <summary>How long dead-lettered messages stay available for inspection and replay.</summary>
    public int DeadLetterRetentionDays { get; set; } = 30;

    /// <summary>
    /// The delay before retry number <paramref name="attempt"/> (1-based), without jitter.
    /// </summary>
    public TimeSpan RetryDelay(int attempt)
    {
        if (RetryBaseDelaySeconds == 0) return TimeSpan.Zero;
        var exponent = Math.Min(Math.Max(attempt - 1, 0), 30);
        var seconds = Math.Min(RetryBaseDelaySeconds * Math.Pow(2, exponent), RetryMaxDelaySeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}
