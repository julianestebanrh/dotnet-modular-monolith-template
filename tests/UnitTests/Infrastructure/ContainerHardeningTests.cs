using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ModularMonolith.UnitTests.Infrastructure;

public sealed class ContainerHardeningTests
{
    [DockerTheory]
    [InlineData("POSTGRES_USER", false)]
    [InlineData("POSTGRES_USER", true)]
    [InlineData("POSTGRES_PASSWORD", false)]
    [InlineData("POSTGRES_PASSWORD", true)]
    [InlineData("JWT_SECRET", false)]
    [InlineData("JWT_SECRET", true)]
    public async Task Compose_RejectsMissingOrEmptyRequiredCredentials(string missing, bool empty)
    {
        var environment = ValidEnvironment();
        environment[missing] = empty ? "" : null;
        var result = await Compose(environment, "--quiet");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains($"{missing} env var is required", result.Error);
        Assert.DoesNotContain("fixture-password", result.Error);
    }

    [DockerFact]
    public async Task Compose_WithOperatorCredentials_PreservesServiceWiringAndPersistence()
    {
        var result = await Compose(ValidEnvironment(), "--format", "json");
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        var services = root.GetProperty("services");
        Assert.Equal("api,postgres,redis", string.Join(',', services.EnumerateObject().Select(p => p.Name).Order()));
        var postgres = services.GetProperty("postgres");
        var postgresEnvironment = postgres.GetProperty("environment");
        Assert.Equal("fixture-owner", postgresEnvironment.GetProperty("POSTGRES_USER").GetString());
        Assert.Equal("fixture-password", postgresEnvironment.GetProperty("POSTGRES_PASSWORD").GetString());
        Assert.Equal("modularmonolith", postgresEnvironment.GetProperty("POSTGRES_DB").GetString());
        Assert.Contains("$$POSTGRES_USER", postgres.GetProperty("healthcheck").GetProperty("test")[1].GetString());
        Assert.Contains("$$POSTGRES_DB", postgres.GetProperty("healthcheck").GetProperty("test")[1].GetString());
        var api = services.GetProperty("api");
        var apiEnvironment = api.GetProperty("environment");
        Assert.Equal("Host=postgres;Port=5432;Database=modularmonolith;Username=fixture-owner;Password=fixture-password",
            apiEnvironment.GetProperty("ConnectionStrings__appdb").GetString());
        Assert.Equal("redis:6379", apiEnvironment.GetProperty("ConnectionStrings__redis").GetString());
        Assert.Equal("Production", apiEnvironment.GetProperty("ASPNETCORE_ENVIRONMENT").GetString());
        Assert.Equal("ModularMonolith", apiEnvironment.GetProperty("JwtSettings__Issuer").GetString());
        Assert.Equal("ModularMonolith", apiEnvironment.GetProperty("JwtSettings__Audience").GetString());
        Assert.Equal("service_healthy", api.GetProperty("depends_on").GetProperty("postgres").GetProperty("condition").GetString());
        Assert.Equal("service_healthy", api.GetProperty("depends_on").GetProperty("redis").GetProperty("condition").GetString());
        Assert.Equal("8080", api.GetProperty("ports")[0].GetProperty("target").ToString());
        Assert.Equal("5000", api.GetProperty("ports")[0].GetProperty("published").GetString());
        Assert.Equal("redis:7-alpine", services.GetProperty("redis").GetProperty("image").GetString());
        Assert.Contains("postgres_data", root.GetProperty("volumes").EnumerateObject().Select(p => p.Name));
        Assert.Contains("redis_data", root.GetProperty("volumes").EnumerateObject().Select(p => p.Name));
    }

    [DockerFact]
    public async Task Compose_StopGracePeriod_ExceedsHostBudgetWithThirtySecondMargin()
    {
        var result = await Compose(ValidEnvironment(), "--format", "json");
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        using var document = JsonDocument.Parse(result.Output);
        var grace = document.RootElement.GetProperty("services").GetProperty("api").GetProperty("stop_grace_period").GetString()!;
        // Compose normalizes durations to minutes/seconds in its public JSON output.
        var match = System.Text.RegularExpressions.Regex.Match(grace, @"^(?:(\d+)m)?(?:(\d+)s)?$");
        Assert.True(match.Success, $"Unexpected duration: {grace}");
        var seconds = (match.Groups[1].Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 60 : 0)
            + (match.Groups[2].Success ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 0);
        var host = new ModularMonolith.Api.Infrastructure.TerminationBudgetOptions().HostShutdownSeconds;
        Assert.True(seconds >= host + 30);
    }

    private static Dictionary<string, string?> ValidEnvironment() => new()
    {
        ["POSTGRES_USER"] = "fixture-owner",
        ["POSTGRES_PASSWORD"] = "fixture-password",
        ["JWT_SECRET"] = "fixture-jwt-not-a-real-secret-32-bytes"
    };

    private static async Task<(int ExitCode, string Output, string Error)> Compose(
        Dictionary<string, string?> environment, params string[] arguments)
    {
        var input = Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(Root(), "docker-compose.full.yml")));
        var result = await DockerCli.Run(input, environment,
            ["compose", "--env-file", OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                "--project-name", "container-hardening-fixture", "-f", "-", "config", .. arguments]);
        return (result.ExitCode, Encoding.UTF8.GetString(result.Output), result.Error);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ModularMonolith.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory.FullName;
    }
}

// Ordinary unit runs remain usable without Docker; skips are explicit discovery results.
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute()
    {
        if (!DockerCli.ComposeAvailable.Value)
            Skip = "Docker Compose unavailable.";
    }
}

public sealed class DockerTheoryAttribute : TheoryAttribute
{
    public DockerTheoryAttribute()
    {
        if (!DockerCli.ComposeAvailable.Value)
            Skip = "Docker Compose unavailable.";
    }
}

internal static class DockerCli
{
    internal static readonly Lazy<bool> ComposeAvailable = new(() => Probe("compose", "version"));

    private static bool Probe(params string[] arguments)
    {
        try { return Run([], null, arguments).GetAwaiter().GetResult().ExitCode == 0; }
        catch (Win32Exception) { return false; }
    }

    internal static async Task<(int ExitCode, byte[] Output, string Error)> Run(
        byte[] input, Dictionary<string, string?>? environment, params string[] arguments)
    {
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // Do not inherit Compose overrides or ambient interpolation settings from an operator shell.
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("COMPOSE_", StringComparison.Ordinal) ||
                     key.StartsWith("SMTP_", StringComparison.Ordinal)).ToArray())
            start.Environment.Remove(key);
        if (environment is not null)
            foreach (var (key, value) in environment)
                start.Environment[key] = value;
        using var process = Process.Start(start)!;
        using var output = new MemoryStream();
        var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
        var readError = process.StandardError.ReadToEndAsync();
        await process.StandardInput.BaseStream.WriteAsync(input);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        await readOutput;
        return (process.ExitCode, output.ToArray(), await readError);
    }
}
