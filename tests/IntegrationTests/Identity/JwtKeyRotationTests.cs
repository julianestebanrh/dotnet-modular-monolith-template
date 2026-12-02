using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;

namespace ModularMonolith.IntegrationTests.Identity;

/// <summary>
/// Rotating the JWT signing secret: tokens signed with a secret listed in JwtSettings:PreviousSecrets stay valid
/// until they expire, new tokens are signed with the new secret and carry its kid, and a retired secret is rejected.
/// </summary>
[Collection("Integration")]
public sealed class JwtKeyRotationTests(IntegrationTestFixture fixture)
{
    private const string FixtureSecret = "test-secret-key-minimum-32-chars-long!!";
    private const string NewSecret = "rotated-secret-key-minimum-32-chars-long!!";

    [Fact]
    public async Task TokenSignedWithAPreviousSecret_IsAccepted_DuringTheRotationWindow()
    {
        var oldToken = TokenFrom(fixture.Factory);
        await using var rotated = Host(NewSecret, previous: FixtureSecret);

        (await MeAsync(rotated, oldToken)).Should().NotBe(HttpStatusCode.Unauthorized);
        (await MeAsync(rotated, TokenFrom(rotated))).Should().NotBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TokenSignedWithARetiredSecret_IsRejected()
    {
        var oldToken = TokenFrom(fixture.Factory);
        await using var rotated = Host(NewSecret, previous: null);

        (await MeAsync(rotated, oldToken)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task NewTokens_CarryTheKeyIdOfTheCurrentSecret()
    {
        await using var rotated = Host(NewSecret, previous: FixtureSecret);

        var token = new JwtSecurityTokenHandler().ReadJwtToken(TokenFrom(rotated));

        token.Header.Kid.Should().Be(JwtSigningKeys.KeyIdOf(NewSecret))
            .And.NotBe(JwtSigningKeys.KeyIdOf(FixtureSecret));
    }

    private WebApplicationFactory<Program> Host(string secret, string? previous) =>
        fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                var values = new Dictionary<string, string?> { ["JwtSettings:Secret"] = secret };
                if (previous is not null)
                    values["JwtSettings:PreviousSecrets:0"] = previous;
                cfg.AddInMemoryCollection(values);
            }));

    private static string TokenFrom(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IJwtService>()
            .GenerateAccessToken(Guid.NewGuid(), $"rotation-{Guid.NewGuid():N}@test.com", ["profile:manage"]);
    }

    private static async Task<HttpStatusCode> MeAsync(WebApplicationFactory<Program> factory, string token)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}
