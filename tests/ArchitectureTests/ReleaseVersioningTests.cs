using System.Text.RegularExpressions;

namespace ModularMonolith.ArchitectureTests;

public sealed class ReleaseVersioningTests
{
    [Fact]
    public void GitVersion_MainBranch_EmitsACleanStableVersion()
    {
        // With GitVersion's default delivery mode the main branch appends the commit count as a pre-release number
        // (1.0.0-241), so the "stable" tag and image tag looked like a pre-release. ContinuousDeployment keeps the
        // version clean (1.0.0), which the main workflow uses for the release tag and the image tag.
        var main = BranchBlock(ReadRootFile("GitVersion.yml"), "main");

        main.Should().Contain("label: \"\"").And.Contain("mode: ContinuousDeployment");
    }

    [Fact]
    public void GitVersion_PrereleaseBranches_KeepTheirLabels()
    {
        var config = ReadRootFile("GitVersion.yml");

        BranchBlock(config, "staging").Should().Contain("label: \"rc\"").And.NotContain("mode:");
        BranchBlock(config, "develop").Should().Contain("label: \"alpha\"").And.NotContain("mode:");
    }

    private static string BranchBlock(string config, string branch)
    {
        var match = Regex.Match(config, $"(?ms)^  {Regex.Escape(branch)}:\\n(?<body>.*?)(?=^  [a-z][a-z-]*:\\n|^[a-z]|\\z)");
        Assert.True(match.Success, $"Branch '{branch}' not found in GitVersion.yml");
        return match.Groups["body"].Value;
    }

    private static string ReadRootFile(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ModularMonolith.slnx")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, name));
    }
}
