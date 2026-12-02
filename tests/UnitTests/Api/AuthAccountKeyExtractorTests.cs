using System.Text.Json;
using ModularMonolith.Api.Middleware;

namespace ModularMonolith.UnitTests.Api;

/// <summary>
/// Unit tests for <see cref="AuthAccountKeyExtractor.TryExtractEmail"/>.
/// The extractor is the pure parsing half of the auth-rate-limit-by-account fix:
/// it turns a raw request body string into a normalized email (lowercased +
/// trimmed) so the rate-limiter partition key can switch from IP to account.
/// The middleware wrapper only adds the "read body once, reset stream" half —
/// parsing is the only part with non-trivial behavior to verify in isolation.
/// </summary>
public sealed class AuthAccountKeyExtractorTests
{
    // ── Happy path ───────────────────────────────────────────────────────────

    [Fact]
    public void TryExtractEmail_WithValidLoginJson_ReturnsNormalizedEmail()
    {
        // The canonical auth DTO shape: { email, password } — extractor returns
        // the email lowercased and trimmed, so equivalent inputs collide on
        // the same partition key.
        const string json = """{"email":"a@b.com","password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeTrue();
        email.Should().Be("a@b.com");
    }

    [Fact]
    public void TryExtractEmail_TrimsWhitespace_AndLowercases()
    {
        // "  Mixed@CASE.COM  " must normalize to "mixed@case.com" — otherwise
        // an attacker rotating "Mixed@case.com" / "MIXED@CASE.COM" / "mixed@case.com "
        // would defeat the per-account partition.
        const string json = """{"email":"  Mixed@CASE.COM  ","password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeTrue();
        email.Should().Be("mixed@case.com");
    }

    // ── Case-insensitive property lookup ─────────────────────────────────────

    [Theory]
    [InlineData("Email")]
    [InlineData("email")]
    [InlineData("EMAIL")]
    [InlineData("eMaIl")]
    public void TryExtractEmail_LooksUpPropertyCaseInsensitively(string propertyName)
    {
        // System.Text.Json is case-sensitive by default. The extractor must
        // use StringComparer.OrdinalIgnoreCase so a client posting { Email: ... }
        // is treated identically to { email: ... } — a client could trivially
        // bypass the partition by capitalising the property name.
        var json = $$"""{"{{propertyName}}":"user@example.com","password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeTrue($"property name '{propertyName}' must be recognized");
        email.Should().Be("user@example.com");
    }

    // ── Missing / malformed / empty inputs ──────────────────────────────────

    [Fact]
    public void TryExtractEmail_WhenEmailFieldMissing_ReturnsFalse()
    {
        // No `email` field — e.g. a future DTO, or a custom client payload. The
        // middleware must NOT throw; the caller falls back to IP partitioning.
        const string json = """{"username":"alice","password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenEmailIsEmpty_ReturnsFalse()
    {
        // `email: ""` would otherwise produce an empty partition key — that
        // collapses ALL "anonymous" requests into one bucket, which is the
        // exact DoS the per-account partition is meant to prevent.
        const string json = """{"email":"","password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenEmailIsWhitespace_ReturnsFalse()
    {
        // `email: "   "` — same reasoning as the empty case above.
        const string json = """{"email":"   ","password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenBodyIsMalformedJson_ReturnsFalse()
    {
        // Truncated/malformed JSON — e.g. a partial upload or a malicious client.
        // The extractor must swallow JsonException; the caller falls back to IP.
        const string json = """{"email":"a@b.com","password":"x""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenBodyIsEmpty_ReturnsFalse()
    {
        var ok = AuthAccountKeyExtractor.TryExtractEmail(string.Empty, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenBodyIsNotJsonObject_ReturnsFalse()
    {
        // A bare JSON array, number, or string is not the shape we expect — no
        // email field exists. Must return false, not throw.
        const string json = "[1,2,3]";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenEmailIsJsonNull_ReturnsFalse()
    {
        // `email: null` — explicit null is not a usable partition key.
        const string json = """{"email":null,"password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenEmailIsNonString_ReturnsFalse()
    {
        // `{ "email": 42 }` is not a string — cannot normalize. Fall back to IP.
        const string json = """{"email":42,"password":"x"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeFalse();
        email.Should().BeNull();
    }

    [Fact]
    public void TryExtractEmail_WhenExtraFieldsPresent_StillExtractsEmail()
    {
        // Real register payload carries more than just email+password
        // (userName, etc.). The extractor must find the email regardless.
        const string json = """{"email":"a@b.com","password":"x","userName":"alice"}""";

        var ok = AuthAccountKeyExtractor.TryExtractEmail(json, out var email);

        ok.Should().BeTrue();
        email.Should().Be("a@b.com");
    }
}