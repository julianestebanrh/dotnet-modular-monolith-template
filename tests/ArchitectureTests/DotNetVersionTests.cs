using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModularMonolith.ArchitectureTests;

public sealed class DotNetVersionTests
{
    [Fact]
    public void GlobalJson_PinsTheSdkToTheNet10Line()
    {
        // Without global.json the CLI uses the newest installed SDK, so a machine with the .NET 11 SDK silently builds
        // this solution with it while CI and the Docker images use 10.x.
        using var document = JsonDocument.Parse(ReadRootFile("global.json"));
        var sdk = document.RootElement.GetProperty("sdk");

        sdk.GetProperty("version").GetString().Should().StartWith("10.0.");
        sdk.GetProperty("rollForward").GetString().Should().Be("latestFeature");
        sdk.GetProperty("allowPrerelease").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void EveryTargetFrameworkDeclaration_IsNet10()
    {
        ReadRootFile("Directory.Build.props").Should().Contain("<TargetFramework>net10.0</TargetFramework>");

        var declarations = Directory.EnumerateFiles(Root(), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "<TargetFrameworks?>(?<value>[^<]*)</TargetFrameworks?>")
                .Select(match => (Project: Path.GetRelativePath(Root(), path), Value: match.Groups["value"].Value)))
            .ToList();

        declarations.Should().OnlyContain(d => d.Value == "net10.0",
            "no project may target another framework, multi-target or move ahead of the shared net10.0 line");
    }

    private static string ReadRootFile(string name) => File.ReadAllText(Path.Combine(Root(), name));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ModularMonolith.slnx")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return directory.FullName;
    }
}
