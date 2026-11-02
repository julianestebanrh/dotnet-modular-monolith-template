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
#if (ExampleModule)
        Assert.Contains("COPY src/Modules/Example/ModularMonolith.Example.csproj", dockerfile);
#endif
        Assert.Contains("USER appuser", dockerfile);
        Assert.Contains("COPY --from=build --chown=appuser:appgroup /app/publish .", dockerfile);
        Assert.Contains("ENTRYPOINT [\"dotnet\", \"ModularMonolith.Api.dll\"]", dockerfile);
        Assert.True(dockerfile.IndexOf("RUN dotnet restore", StringComparison.Ordinal) <
                    dockerfile.IndexOf("COPY . .", StringComparison.Ordinal));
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
