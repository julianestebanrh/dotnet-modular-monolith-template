namespace ModularMonolith.Shared.Application.Constants;

public static class FeatureFlags
{
    /// <summary>
    /// Gates Example module features. Toggle via Microsoft.FeatureManagement or FakeFeatureManager in tests.
    /// </summary>
    public const string ExampleFeature = "ExampleFeature";
}
