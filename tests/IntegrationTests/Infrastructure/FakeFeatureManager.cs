using System.Collections.Concurrent;
using Microsoft.FeatureManagement;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// Controllable IFeatureManager for integration tests.
/// Defaults all flags to disabled; call Set() to enable specific flags.
/// </summary>
internal sealed class FakeFeatureManager : IFeatureManager
{
    private readonly ConcurrentDictionary<string, bool> _flags = new();

    public void Set(string feature, bool enabled) => _flags[feature] = enabled;

    public Task<bool> IsEnabledAsync(string feature) =>
        Task.FromResult(_flags.GetValueOrDefault(feature, false));

    public Task<bool> IsEnabledAsync<TContext>(string feature, TContext context) =>
        IsEnabledAsync(feature);

    public IAsyncEnumerable<string> GetFeatureNamesAsync() =>
        AsyncEnumerable.Empty<string>();
}
