namespace ModularMonolith.Modules.Files.Jobs;

/// <summary>
/// Files:Generation options. ProcessingLeaseMinutes defaults to 10 (valid range 1–240).
/// The lease must exceed the expected render/storage duration; abandoned claims can then be reclaimed.
/// </summary>
public sealed class FileGenerationOptions
{
    public int ProcessingLeaseMinutes { get; set; } = 10;
}
