using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>Keeps deployment files aligned with what the application and the commit hook actually accept.</summary>
public sealed class DeploymentConfigTests
{
    [Fact]
    public void DockerAppSettings_UseTheConnectionStringNamesTheApplicationReads()
    {
        var root = FindRepositoryRoot();
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "src", "Api", "appsettings.Docker.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        var names = document.RootElement.GetProperty("ConnectionStrings").EnumerateObject().Select(p => p.Name);

        names.Should().BeEquivalentTo("appdb", "redis");
    }

    [Fact]
    public void FullCompose_SuppliesTheConnectionStringNamesTheApplicationReads()
    {
        var compose = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docker-compose.full.yml"));

        compose.Should().Contain("ConnectionStrings__appdb:").And.Contain("ConnectionStrings__redis:")
            .And.NotContain("ConnectionStrings__Database").And.NotContain("ConnectionStrings__Cache");
    }

    [Theory]
    [InlineData("feat(api)!: drop the v1 route")]
    [InlineData("feat!: drop the v1 route")]
    [InlineData("fix(auth)!: reject legacy tokens")]
    [InlineData("refactor(core)!: rename the port")]
    public void GitVersion_BumpsMajorForEveryBreakingFormatTheCommitHookAccepts(string message)
    {
        Regex.IsMatch(message, MajorBumpPattern(), RegexOptions.None).Should().BeTrue();
    }

    private static string MajorBumpPattern()
    {
        var yaml = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "GitVersion.yml"));
        var line = Regex.Match(yaml, "^major-version-bump-message: \"(.*)\"\\s*$", RegexOptions.Multiline);
        line.Success.Should().BeTrue();
        return line.Groups[1].Value.Replace("\\\\", "\\");
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModularMonolith.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
