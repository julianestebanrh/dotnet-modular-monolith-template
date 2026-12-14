namespace ModularMonolith.ArchitectureTests;

public sealed class ContainerHardeningTests
{
    private const string EnvironmentRules = """
        **/.env
        **/.env.*
        **/secrets.json
        **/secrets.*.json
        **/secrets/
        **/.secrets/
        **/credentials/
        **/appsettings.Local.json
        **/appsettings.*.local.json
        **/appsettings.*.Local.json
        **/docker-compose.override.yml
        **/docker-compose.override.yaml
        """;
    private const string CertificateRules = """
        **/certs/
        **/certificates/
        **/*.pfx
        **/*.p12
        **/*.pem
        **/*.key
        **/*.crt
        **/*.cer
        **/id_rsa*
        **/id_ed25519*
        """;
    private const string LocalStateRules = """
        **/.git/
        **/.vs/
        **/.idea/
        **/.vscode/
        **/.aspire/
        **/.codegraph/
        **/.atl/
        **/*.user
        **/*.suo
        **/.DS_Store
        """;
    private const string GeneratedRules = """
        **/bin/
        **/obj/
        **/node_modules/
        **/artifacts/
        **/out/
        **/publish/
        **/TestResults/
        **/coverage/
        **/*.trx
        **/*.coverage
        **/*.nupkg
        **/*.snupkg
        """;

    [Theory]
    [InlineData(EnvironmentRules)]
    [InlineData(CertificateRules)]
    [InlineData(LocalStateRules)]
    [InlineData(GeneratedRules)]
    public void BuildContext_MustExplicitlyExcludeEachLocalMaterialCategory(string requiredRules)
    {
        var actual = Rules(ReadRootFile(".dockerignore"));
        foreach (var rule in Rules(requiredRules))
            Assert.Contains(rule, actual);
    }

    [Fact]
    public void BuildContext_MustNotAddBroadExclusionsThatHideTrackedBuildInputs()
    {
        // Structural guard only; the separate synthetic filesystem check uses Docker's matcher.
        var allowed = Rules(string.Join('\n', EnvironmentRules, CertificateRules, LocalStateRules, GeneratedRules));
        foreach (var rule in Rules(ReadRootFile(".dockerignore")))
            Assert.Contains(rule, allowed);
    }

    private static HashSet<string> Rules(string text) => text.Split('\n', StringSplitOptions.TrimEntries)
        .Where(line => line.Length > 0 && !line.StartsWith('#')).ToHashSet(StringComparer.Ordinal);

    [Theory]
    [InlineData("POSTGRES_USER")]
    [InlineData("POSTGRES_PASSWORD")]
    public void FullCompose_DatabaseCredentials_MustBeRequiredAndSharedWithApi(string variable)
    {
        var compose = ReadRootFile("docker-compose.full.yml");
        var required = $"${{{variable}:?{variable} env var is required}}";

        Assert.Equal(2, compose.Split(required, StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("Username=postgres;Password=postgres", compose);
        Assert.Contains("pg_isready -U \\\"$$POSTGRES_USER\\\" -d \\\"$$POSTGRES_DB\\\"", compose);
    }

    [Fact]
    public void Dockerfile_PreservesRestoreInputsAndNonRootRuntime()
    {
        var dockerfile = ReadRootFile("Dockerfile");
        Assert.Contains("COPY ModularMonolith.slnx .", dockerfile);
        Assert.Contains("COPY Directory.Build.props .", dockerfile);
        Assert.Contains("COPY Directory.Packages.props .", dockerfile);
#if (IncludePdf)
        Assert.Contains("COPY src/Modules/Files/ModularMonolith.Files.csproj", dockerfile);
#endif
#if (SampleEnabled)
        Assert.Contains("COPY src/Modules/Certificates/ModularMonolith.Certificates.csproj", dockerfile);
#endif
#if (ExampleModule)
        Assert.Contains("COPY src/Modules/Example/ModularMonolith.Example.csproj", dockerfile);
#endif
        Assert.Contains("USER $APP_UID", dockerfile);
        Assert.Contains("COPY --from=build --chown=app:app /app/publish .", dockerfile);
        // The base images have no addgroup/adduser; a RUN creating a user fails the image build.
        Assert.DoesNotContain("RUN addgroup", dockerfile);
        Assert.Matches(@"FROM mcr\.microsoft\.com/dotnet/sdk:10\.0@sha256:[0-9a-f]{64} AS build", dockerfile);
        Assert.Matches(@"FROM mcr\.microsoft\.com/dotnet/aspnet:10\.0@sha256:[0-9a-f]{64} AS runtime", dockerfile);
        Assert.Contains("ENTRYPOINT [\"dotnet\", \"ModularMonolith.Api.dll\"]", dockerfile);
        Assert.True(dockerfile.IndexOf("RUN dotnet restore", StringComparison.Ordinal) <
                    dockerfile.IndexOf("COPY . .", StringComparison.Ordinal));
    }

    [Fact]
    public void Dockerfile_UpgradesOsPackagesInTheRuntimeStage_BeforeDroppingRoot()
    {
        // Microsoft rebuilds the base image on its own schedule, so Ubuntu security fixes can lag behind the archive
        // for days and the CI image scan (fixed High/Critical findings fail) blocks every build. The upgrade runs as
        // root in the runtime stage, before USER switches to the non-root app user.
        var dockerfile = ReadRootFile("Dockerfile");
        var runtime = dockerfile[dockerfile.IndexOf("AS runtime", StringComparison.Ordinal)..];

        var upgrade = runtime.IndexOf("apt-get upgrade", StringComparison.Ordinal);
        var user = runtime.IndexOf("USER $APP_UID", StringComparison.Ordinal);

        Assert.True(upgrade >= 0, "The runtime stage must upgrade OS packages");
        Assert.True(user > upgrade, "The upgrade must run before USER $APP_UID");
        Assert.Contains("rm -rf /var/lib/apt/lists/*", runtime);
    }

    [Fact]
    public void Dockerfile_CopiesEveryProjectTheApiReferences_BeforeRestore()
    {
        // A ProjectReference whose .csproj is not copied before `dotnet restore` leaves it out of the assets file,
        // and `dotnet publish --no-restore` then fails inside the image build only.
        var dockerfile = ReadRootFile("Dockerfile");
        var api = ReadRootFile(Path.Combine("src", "Api", "ModularMonolith.Api.csproj"));
        var restoreAt = dockerfile.IndexOf("RUN dotnet restore", StringComparison.Ordinal);

        var references = System.Text.RegularExpressions.Regex.Matches(api, "ProjectReference Include=\"..\\\\(?<path>[^\"]+)\"")
            .Select(match => "src/" + match.Groups["path"].Value.Replace('\\', '/'))
            .ToList();

        references.Should().NotBeEmpty();
        foreach (var reference in references)
        {
            var copy = dockerfile.IndexOf($"COPY {reference}", StringComparison.Ordinal);
            Assert.True(copy >= 0 && copy < restoreAt, $"Dockerfile must COPY {reference} before restore");
        }
    }

    [Fact]
    public void MainWorkflow_PublishesTheStableRelease_OnlyAfterTheImageIsScannedAndPushed()
    {
        // A failed vulnerability scan must block the release: the release job needs the image job, and the
        // test job that runs first must not create the release itself.
        var workflow = ReadRootFile(Path.Combine(".github", "workflows", "ci-main.yml"));

        JobBlock(workflow, "ci").Should().NotContain("action-gh-release").And.Contain("contents: read")
            .And.NotContain("contents: write");

        var release = JobBlock(workflow, "release");
        release.Should().Contain("action-gh-release").And.Contain("prerelease: false")
            .And.Contain("needs: [ci, image]").And.Contain("contents: write")
            .And.Contain("target_commitish: ${{ github.sha }}");

        JobBlock(workflow, "image").Should().NotContain("contents: write");
        JobBlock(workflow, "deploy-production").Should().Contain("needs: [ci, image, release]");
    }

    private static string JobBlock(string workflow, string job)
    {
        var match = System.Text.RegularExpressions.Regex.Match(workflow,
            $"(?ms)^  {System.Text.RegularExpressions.Regex.Escape(job)}:\\n(?<body>.*?)(?=^  [a-z][a-z-]*:\\n|\\z)");
        Assert.True(match.Success, $"Job '{job}' not found in ci-main.yml");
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
