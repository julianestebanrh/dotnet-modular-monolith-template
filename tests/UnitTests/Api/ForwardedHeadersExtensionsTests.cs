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
}