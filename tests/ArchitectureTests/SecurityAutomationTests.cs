using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ModularMonolith.ArchitectureTests;

public sealed class SecurityAutomationTests
{
    // Vulnerable fixtures are trimmed from REAL `dotnet list package --vulnerable --include-transitive` runs with the
    // SDK's default audit settings: the restore warning (NU1903) precedes the table, so it must classify as vulnerable.
    [Theory]
    [InlineData("  Determining projects to restore...\n/x/p.csproj : warning NU1903: Package 'Newtonsoft.Json' 12.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr [/x/ModularMonolith.slnx]\n  Restored /x/p.csproj (in 1 sec).\n\nThe following sources were used:\n   https://api.nuget.org/v3/index.json\n\nProject `p` has the following vulnerable packages\n   [net10.0]: \n   Top-level Package      Requested   Resolved   Severity   Advisory URL\n   > Newtonsoft.Json      12.0.1      12.0.1     High       https://github.com/advisories/GHSA-5crp-9r3c-p9vr\n", 1, "Vulnerable packages detected.")]
    [InlineData("/x/p.csproj : warning NU1903: Package 'Newtonsoft.Json' 12.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr [/x/ModularMonolith.slnx]\nProject `p` has the following vulnerable packages\n   [net10.0]: \n   Transitive Package      Resolved   Severity   Advisory URL\n   > Newtonsoft.Json       12.0.1     High       https://github.com/advisories/GHSA-5crp-9r3c-p9vr\n", 1, "Vulnerable packages detected.")]
    // The repository's TreatWarningsAsErrors turns the audit warning into a restore failure.
    [InlineData("/x/p.csproj : error NU1903: Warning As Error: Package 'Newtonsoft.Json' 12.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr [/x/ModularMonolith.slnx]\n  Failed to restore /x/p.csproj (in 65 ms).\n", 1, "Vulnerable packages detected.")]
    // The vulnerable-table header without a recognizable row must not be mistaken for a clean run.
    [InlineData("Project `p` has the following vulnerable packages\n   [net10.0]: \n", 2, "Vulnerability scan incomplete: unrecognized or empty output.")]
    [InlineData("The given project `Example` has no vulnerable packages given the current sources.\n", 0, "No vulnerable packages reported.")]
    [InlineData("error: Unable to load the service index for source https://api.nuget.org/v3/index.json.\n", 2, "Vulnerability scan incomplete: command or feed failure.")]
    [InlineData("warning NU1900: Error occurred while getting package vulnerability data.\nThe given project `Example` has no vulnerable packages given the current sources.\n", 2, "Vulnerability scan incomplete: command or feed failure.")]
    // Localized output must fail closed; the script forces English, so this can only come from a bypassed environment.
    [InlineData("El proyecto \"p\" especificado no tiene paquetes vulnerables en los or\u00edgenes actuales.\n", 2, "Vulnerability scan incomplete: unrecognized or empty output.")]
    [InlineData("", 2, "Vulnerability scan incomplete: unrecognized or empty output.")]
    public async Task VulnerabilityGate_ClassifiesOutput(string output, int expectedExit, string message)
    {
        var scratch = Directory.CreateTempSubdirectory("vulnerability-gate-");
        try
        {
            var fixture = Path.Combine(scratch.FullName, "output.txt");
            await File.WriteAllTextAsync(fixture, output);
            var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Path.Combine(Root(), "scripts/check-vulnerable-packages.sh"));
            start.ArgumentList.Add("--input-file");
            start.ArgumentList.Add(fixture);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            process.ExitCode.Should().Be(expectedExit);
            (await stdout).Should().Be(output + (expectedExit == 0 ? message + "\n" : ""));
            (await stderr).Should().Be(expectedExit == 0 ? "" : message + "\n");
            (await File.ReadAllTextAsync(fixture)).Should().Be(output);
        }
        finally { scratch.Delete(recursive: true); }
    }

    [Fact]
    public void Dependabot_HasExistingDirectoriesAndRequiredWeeklyConfiguration()
    {
        // No YAML dependency: intentionally validate the small, fixed block-style configuration.
        var text = Read(".github/dependabot.yml");
        text.Should().StartWith("version: 2\nupdates:\n");
        var blocks = Regex.Split(text, "(?m)^  - package-ecosystem: ").Skip(1).ToArray();
        blocks.Should().HaveCount(5);
        blocks.Select(b => b.Split('\n')[0].Trim('"')).Should().BeEquivalentTo("nuget", "github-actions", "npm", "docker", "docker-compose");
        foreach (var block in blocks)
        {
            var directory = Regex.Match(block, "(?m)^    directory: \"(/[^\"]*)\"$");
            directory.Success.Should().BeTrue();
            Directory.Exists(Path.Combine(Root(), directory.Groups[1].Value.TrimStart('/'))).Should().BeTrue();
            block.Should().Contain("    schedule:\n      interval: weekly\n").And.Contain("    open-pull-requests-limit: 5\n");
        }
        blocks.Single(b => b.StartsWith("\"npm\"", StringComparison.Ordinal)).Should().Contain("directory: \"/tools/email-templates\"");
        foreach (var ecosystem in new[] { "nuget", "github-actions", "docker", "docker-compose" })
            blocks.Single(b => b.StartsWith($"\"{ecosystem}\"", StringComparison.Ordinal)).Should().Contain("directory: \"/\"");
        var nuget = blocks.Single(b => b.StartsWith("\"nuget\"", StringComparison.Ordinal));
        nuget.Should().Contain("groups:").And.Contain("update-types: [minor, patch]")
            .And.Contain("dependency-name: xunit").And.Contain("dependency-name: MessagePack").And.Contain("dependency-name: Microsoft.OpenApi");
        File.Exists(Path.Combine(Root(), "tools/email-templates/package-lock.json")).Should().BeTrue();
        File.Exists(Path.Combine(Root(), "tools/email-templates/package.json")).Should().BeTrue();
    }

    [Fact]
    public void Workflows_UseGateAndScheduleHasOnlyReadPermission()
    {
        foreach (var path in new[] { ".github/workflows/ci-pr.yml", ".github/workflows/ci-main.yml", ".github/workflows/security-scheduled.yml" })
            Read(path).Should().Contain("run: bash scripts/check-vulnerable-packages.sh");
        var schedule = Read(".github/workflows/security-scheduled.yml");
        schedule.Should().Contain("schedule:").And.Contain("cron:").And.NotContain("secrets.");
        Regex.Match(schedule, "(?ms)^permissions:\\n(.*?)^jobs:").Groups[1].Value.Should().Be("  contents: read\n\n");
        Regex.Count(schedule, "(?m)^ *permissions:").Should().Be(1);
        Read("Jenkinsfile").Should().Contain("bash scripts/check-vulnerable-packages.sh");
    }

    [Fact]
    public void SecurityPolicy_IsAnAdopterTemplateWithoutInventedContact()
    {
        var policy = Read("SECURITY.md");
        policy.Should().Contain("<adoption-specific security contact>").And.Contain("<acknowledgement target>")
            .And.Contain("<triage target>").And.Contain("<disclosure target>").And.Contain("latest release line")
            .And.Contain("before publishing");
        Regex.IsMatch(policy, @"[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}|https?://").Should().BeFalse();
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(Root(), path));
    private static string Root()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModularMonolith.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
