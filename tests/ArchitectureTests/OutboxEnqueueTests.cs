using System.Text.RegularExpressions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Handlers stage Contracts events through <c>IOutboxContext.Enqueue</c> and never touch
/// <c>OutboxMessage</c> or <c>OutboxMessages</c> directly.
/// </summary>
public sealed partial class OutboxEnqueueTests
{
    [GeneratedRegex(@"\bOutboxMessages?\b")]
    private static partial Regex OutboxMessageUsage();

    [Fact]
    public void FeaturesAndEventHandlers_MustNotUseOutboxMessageDirectly()
    {
        var srcDir = FindSrcDirectory();
        srcDir.Should().NotBeNull("the repository root must be discoverable from the test output directory");

        var modulesDir = Path.Combine(srcDir!, "Modules");
        var violations = Directory.GetFiles(modulesDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}Features{Path.DirectorySeparatorChar}") ||
                        f.Contains($"{Path.DirectorySeparatorChar}EventHandlers{Path.DirectorySeparatorChar}") ||
                        f.Contains($"{Path.DirectorySeparatorChar}Jobs{Path.DirectorySeparatorChar}"))
            .Where(f => OutboxMessageUsage().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(srcDir!, f))
            .ToList();

        violations.Should().BeEmpty(
            because: "handlers and jobs must call dbContext.Enqueue(event, utcNow) instead of writing OutboxMessage rows");
    }

    private static string? FindSrcDirectory()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModularMonolith.slnx")))
                return Path.Combine(dir.FullName, "src");
            dir = dir.Parent;
        }
        return null;
    }
}
