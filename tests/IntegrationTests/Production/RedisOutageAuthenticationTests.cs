using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;

namespace ModularMonolith.IntegrationTests.Production;

public sealed class RedisOutageAuthenticationTests(RedisOutageFixture fixture) : IClassFixture<RedisOutageFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidToken_WhenRedisIsDown_ReturnsSafeBounded503(bool logout)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var token = scope.ServiceProvider.GetRequiredService<IJwtService>()
            .GenerateAccessToken(Guid.NewGuid(), "outage@example.test", []);
        var jti = new JwtSecurityTokenHandler().ReadJwtToken(token).Id;
        using var request = new HttpRequestMessage(logout ? HttpMethod.Post : HttpMethod.Get,
            logout ? "api/v1/auth/logout" : "api/v1/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (logout) request.Content = JsonContent.Create(new { refreshToken = "synthetic-refresh" });

        var timer = Stopwatch.StartNew();
        using var response = await fixture.Client.SendAsync(request);
        timer.Stop();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        timer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4));
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(1));
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var body = await response.Content.ReadAsStringAsync();
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(503);
        body.Should().NotContain(token).And.NotContain(jti).And.NotContain("synthetic-refresh")
            .And.NotContain("RedisConnectionException").And.NotContain("StackExchange");
    }

    [Fact]
    public async Task AnonymousAndHealthRequests_RemainAvailableDuringRedisOutage()
    {
        using var anonymous = await fixture.Client.GetAsync("api/v1/auth/me");
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        anonymous.Headers.RetryAfter.Should().BeNull();
        using var live = await fixture.Client.GetAsync("/health/live");
        using var ready = await fixture.Client.GetAsync("/health/ready");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
