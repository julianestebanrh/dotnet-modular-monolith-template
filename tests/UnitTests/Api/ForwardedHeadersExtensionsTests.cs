using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using ModularMonolith.Api.Extensions;

namespace ModularMonolith.UnitTests.Api;

public sealed class ForwardedHeadersExtensionsTests
{
    private static IConfiguration BuildConfig(params (string Key, string Value)[] entries)
    {
        var dict = entries.ToDictionary(e => e.Key, e => (string?)e.Value);
        return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
    }

    // ── ForwardLimit — REQ-FH-02 ──────────────────────────────────────────────

    [Fact]
    public void BuildForwardedHeadersOptions_AlwaysSetsForwardLimitToOne()
    {
        // REQ-FH-02: configuration MUST NOT claim support for multi-hop proxy chains.
        // ForwardLimit = 1 means only one hop is trusted regardless of headers received.
        var config = BuildConfig();

        var options = ForwardedHeadersExtensions.BuildForwardedHeadersOptions(config);

        options.ForwardLimit.Should().Be(1);
    }

    // ── Forwarded headers set — REQ-FH-01 ────────────────────────────────────

    [Fact]
    public void BuildForwardedHeadersOptions_IncludesXForwardedForAndXForwardedProto()
    {
        // REQ-FH-01: forwarded headers MUST process X-Forwarded-For (client IP)
        // and X-Forwarded-Proto (original scheme) for trusted-proxy scenarios.
        var config = BuildConfig();

        var options = ForwardedHeadersExtensions.BuildForwardedHeadersOptions(config);

        options.ForwardedHeaders.Should().HaveFlag(ForwardedHeaders.XForwardedFor);
        options.ForwardedHeaders.Should().HaveFlag(ForwardedHeaders.XForwardedProto);
    }

    // ── KnownProxies from config — REQ-FH-01 ─────────────────────────────────

    [Fact]
    public void BuildForwardedHeadersOptions_ReadsKnownProxiesFromConfig()
    {
        var config = BuildConfig(
            ("ForwardedHeaders:KnownProxies:0", "10.0.0.1"),
            ("ForwardedHeaders:KnownProxies:1", "10.0.0.2"));

        var options = ForwardedHeadersExtensions.BuildForwardedHeadersOptions(config);

        options.KnownProxies.Should().Contain(IPAddress.Parse("10.0.0.1"));
        options.KnownProxies.Should().Contain(IPAddress.Parse("10.0.0.2"));
        options.KnownProxies.Should().HaveCount(2);
    }

    // ── KnownNetworks from config (CIDR) — REQ-FH-01 ─────────────────────────

    [Fact]
    public void BuildForwardedHeadersOptions_ReadsKnownNetworksFromConfig()
    {
        var config = BuildConfig(
            ("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/8"),
            ("ForwardedHeaders:KnownNetworks:1", "192.168.0.0/16"));

        var options = ForwardedHeadersExtensions.BuildForwardedHeadersOptions(config);

        options.KnownIPNetworks.Should().HaveCount(2);
        // CIDR /8 prefix — first three octets zero, network address 10.0.0.0
        options.KnownIPNetworks[0].BaseAddress.Should().Be(IPAddress.Parse("10.0.0.0"));
        options.KnownIPNetworks[0].PrefixLength.Should().Be(8);
        options.KnownIPNetworks[1].BaseAddress.Should().Be(IPAddress.Parse("192.168.0.0"));
        options.KnownIPNetworks[1].PrefixLength.Should().Be(16);
    }

    // ── Clears defaults — REQ-FH-01 ──────────────────────────────────────────

    [Fact]
    public void BuildForwardedHeadersOptions_WithEmptyConfig_ClearsDefaultKnownProxiesAndNetworks()
    {
        // ASP.NET Core seeds KnownIPNetworks with 127.0.0.1/8 by default — we MUST clear
        // that so untrusted proxies cannot inject headers through loopback.
        var config = BuildConfig();

        var options = ForwardedHeadersExtensions.BuildForwardedHeadersOptions(config);

        options.KnownProxies.Should().BeEmpty();
        options.KnownIPNetworks.Should().BeEmpty();
    }

    // ── Mixed proxies + networks — REQ-FH-01 ─────────────────────────────────

    [Fact]
    public void BuildForwardedHeadersOptions_WithBothProxiesAndNetworks_CombinesThem()
    {
        var config = BuildConfig(
            ("ForwardedHeaders:KnownProxies:0", "10.0.0.1"),
            ("ForwardedHeaders:KnownNetworks:0", "192.168.0.0/16"));

        var options = ForwardedHeadersExtensions.BuildForwardedHeadersOptions(config);

        options.KnownProxies.Should().ContainSingle().Which.Should().Be(IPAddress.Parse("10.0.0.1"));
        options.KnownIPNetworks.Should().ContainSingle()
            .Which.BaseAddress.Should().Be(IPAddress.Parse("192.168.0.0"));
    }

    // ── DecideAction — fail-closed contract (Layers 1/2/3) ──────────────────

    [Theory]
    [InlineData("Production")]
    [InlineData("production")] // case-insensitive — matches Hosting.Environments.Production semantics
    public void DecideAction_WhenProductionWithoutTrustedProxy_ReturnsFailFast(string environmentName)
    {
        // LAYER 3: Production with no ForwardedHeaders:KnownProxies / KnownNetworks MUST
        // refuse to start. An empty allowlist means "trust every source" in
        // ForwardedHeadersMiddleware — registering it would let any client spoof
        // X-Forwarded-For and silently bypass the rate limiter.
        var config = BuildConfig();

        var action = ForwardedHeadersExtensions.DecideAction(config, environmentName);

        action.Should().Be(ForwardedHeadersExtensions.ForwardedHeadersAction.FailFast,
            "Production without a configured trusted proxy MUST refuse to start " +
            "(Layer 3 — empty allowlist means 'trust every source')");
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Docker")]
    [InlineData("Testing")]
    public void DecideAction_WhenNonProductionWithoutTrustedProxy_ReturnsSkip(string environmentName)
    {
        // LAYER 2: Non-Production environments with no trusted-proxy config MUST fall
        // through to "skip the middleware with a warning" — they do not refuse to
        // start, but they also do not silently trust every X-Forwarded-For.
        var config = BuildConfig();

        var action = ForwardedHeadersExtensions.DecideAction(config, environmentName);

        action.Should().Be(ForwardedHeadersExtensions.ForwardedHeadersAction.Skip,
            $"non-Production environment '{environmentName}' without a trusted proxy MUST skip " +
            "the middleware (Layer 2) rather than trust every source or refuse to start");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void DecideAction_WhenTrustedProxyConfigured_AlwaysReturnsRegister(string environmentName)
    {
        // With a valid trusted proxy configured, the middleware MUST register in
        // every environment — the fail-closed contract only kicks in when config is
        // missing.
        var config = BuildConfig(("ForwardedHeaders:KnownProxies:0", "10.0.0.1"));

        var action = ForwardedHeadersExtensions.DecideAction(config, environmentName);

        action.Should().Be(ForwardedHeadersExtensions.ForwardedHeadersAction.Register,
            "a configured trusted proxy MUST register the middleware regardless of environment");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void DecideAction_WhenTrustedNetworkConfigured_AlwaysReturnsRegister(string environmentName)
    {
        // CIDR-only configuration (no KnownProxies entries) is also valid — a
        // reverse proxy farm behind a CIDR must be recognised just like a
        // single-IP KnownProxies entry.
        var config = BuildConfig(("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/8"));

        var action = ForwardedHeadersExtensions.DecideAction(config, environmentName);

        action.Should().Be(ForwardedHeadersExtensions.ForwardedHeadersAction.Register,
            "a configured trusted network (CIDR) MUST register the middleware " +
            "regardless of environment");
    }

    [Fact]
    public void DecideAction_WhenMalformedConfigEntries_ReturnsFailFastInProduction()
    {
        // Garbage in the config (an unparseable IP) MUST be treated as "no trusted
        // source configured" — the loop silently skips unparseable entries, so the
        // resulting allowlist is empty and Production must refuse to start.
        var config = BuildConfig(
            ("ForwardedHeaders:KnownProxies:0", "not-an-ip-address"),
            ("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/garbage-prefix"));

        var action = ForwardedHeadersExtensions.DecideAction(config, "Production");

        action.Should().Be(ForwardedHeadersExtensions.ForwardedHeadersAction.FailFast,
            "unparseable config entries leave the allowlist empty, which still " +
            "means 'trust every source' — Production MUST refuse to start");
    }

    [Fact]
    public void DecideAction_WhenOneValidAndOneMalformedEntry_StillReturnsRegister()
    {
        // Partial validity: one valid proxy + one garbage entry must still register,
        // because at least one trusted source is configured. The malformed entry is
        // silently dropped — there is no throw for malformed config.
        var config = BuildConfig(
            ("ForwardedHeaders:KnownProxies:0", "10.0.0.1"),
            ("ForwardedHeaders:KnownProxies:1", "garbage"));

        var action = ForwardedHeadersExtensions.DecideAction(config, "Production");

        action.Should().Be(ForwardedHeadersExtensions.ForwardedHeadersAction.Register,
            "at least one valid trusted source MUST register the middleware, " +
            "even if other entries are unparseable");
    }
}