using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.Login;

namespace ModularMonolith.IntegrationTests.Production;

public sealed class RedisOutageAuthenticationTests(RedisOutageFixture fixture) : IClassFixture<RedisOutageFixture>
{
    [Fact]
    public async Task UnavailableRedisEndpoint_ClosesConnectionsAtOnceAndCannotBeReusedByAnotherListener()
    {
        // A stopped container frees its host port, and another container of the suite can claim it: Redis clients
        // would then talk to a different protocol and wait out their timeout. The endpoint must stay dead and fast.
        using var client = new System.Net.Sockets.TcpClient();
        var timer = Stopwatch.StartNew();
        await client.ConnectAsync(IPAddress.Loopback, fixture.UnavailableRedisPort);
        var buffer = new byte[1];
        var read = await client.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        read.Should().Be(0, "the dead endpoint closes the connection without speaking Redis");
        timer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));

        using var other = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        var claim = () => other.Bind(new IPEndPoint(IPAddress.Loopback, fixture.UnavailableRedisPort));
        claim.Should().Throw<System.Net.Sockets.SocketException>("the port is held for the lifetime of the fixture");
    }

    [Fact]
    public async Task AuthenticationAndLogout_WorkWithoutRedis_RevokedTokenIsRejected()
    {
        var email = $"outage-{Guid.NewGuid():N}@example.test";
        const string password = "Password1!";
        using var registered = await SendBoundedAsync(() => fixture.Client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName = $"outage_{Guid.NewGuid():N}" }));
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            (await users.ConfirmEmailAsync(user, await users.GenerateEmailConfirmationTokenAsync(user))).Succeeded.Should().BeTrue();
        }
        using var login = await SendBoundedAsync(() => fixture.Client.PostAsJsonAsync("api/v1/auth/login", new { email, password }));
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var session = (await login.Content.ReadFromJsonAsync<LoginResponse>())!;
        using var refreshed = await SendBoundedAsync(() => fixture.Client.PostAsJsonAsync("api/v1/auth/refresh", new { refreshToken = session.RefreshToken }));
        refreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        var rotated = (await refreshed.Content.ReadFromJsonAsync<LoginResponse>())!;

        using var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", rotated.AccessToken);
        using var valid = await SendBoundedAsync(() => client.GetAsync("api/v1/auth/me"));
        valid.StatusCode.Should().Be(HttpStatusCode.OK);
        using var logout = await SendBoundedAsync(() => client.PostAsJsonAsync("api/v1/auth/logout", new { refreshToken = rotated.RefreshToken }));
        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await logout.Content.ReadAsStringAsync()).Should().BeEmpty();
        using var rejected = await SendBoundedAsync(() => client.GetAsync("api/v1/auth/me"));
        rejected.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        rejected.Headers.RetryAfter.Should().BeNull();
        using var refreshRejected = await SendBoundedAsync(() => fixture.Client.PostAsJsonAsync("api/v1/auth/refresh", new { refreshToken = rotated.RefreshToken }));
        refreshRejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnonymousAndHealthRequests_RemainAvailableDuringRedisOutage()
    {
        using var anonymous = await SendBoundedAsync(() => fixture.Client.PostAsJsonAsync("api/v1/auth/forgot-password", new { email = $"unknown-{Guid.NewGuid():N}@example.test" }));
        anonymous.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var protectedRoute = await SendBoundedAsync(() => fixture.Client.GetAsync("api/v1/auth/me"));
        protectedRoute.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var live = await SendBoundedAsync(() => fixture.Client.GetAsync("/health/live"));
        using var ready = await SendBoundedAsync(() => fixture.Client.GetAsync("/health/ready"));
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<HttpResponseMessage> SendBoundedAsync(Func<Task<HttpResponseMessage>> send)
    {
        var timer = Stopwatch.StartNew();
        var response = await send();
        timer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        return response;
    }
}
