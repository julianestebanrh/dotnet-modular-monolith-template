using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Administration.Features.GetAllUsers;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.IntegrationTests.Production;

public sealed class RedisOutageCacheTests(RedisOutageFixture fixture) : IClassFixture<RedisOutageFixture>
{
    [Fact]
    public async Task CachedQuery_RemainsAvailableOverHttpWithRedisDown()
    {
        var email = $"cache-outage-{Guid.NewGuid():N}@example.test";
        using var registered = await fixture.Client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password = "Password1!", userName = $"cache_{Guid.NewGuid():N}" });
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        using var scope = fixture.Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        // Preserve the registered pipeline checks and exercise its authenticated HTTP route too.
        var handler = services.GetRequiredService<IQueryHandler<GetAllUsersQuery, PagedResult<UserDto>>>();
        await services.GetRequiredService<IUserManagementService>().GetAllUsersAsync(null, 1, CancellationToken.None);
        var first = Stopwatch.StartNew();
        var result = await handler.Handle(new GetAllUsersQuery(null, 17), CancellationToken.None);
        first.Stop();
        result.IsError.Should().BeFalse();
        result.Value.Items.Should().Contain(user => user.Email == email);
        first.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));

        var subsequent = Stopwatch.StartNew();
        var second = await handler.Handle(new GetAllUsersQuery(null, 18), CancellationToken.None);
        subsequent.Stop();
        second.IsError.Should().BeFalse();
        second.Value.Items.Should().Contain(user => user.Email == email);
        subsequent.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));

        var token = services.GetRequiredService<IJwtService>()
            .GenerateAccessToken(Guid.NewGuid(), "outage-cache@example.test", ["users:manage"]);
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/admin/users?pageSize=17");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var httpTimer = Stopwatch.StartNew();
        using var response = await fixture.Client.SendAsync(request);
        httpTimer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.RetryAfter.Should().BeNull();
        (await response.Content.ReadAsStringAsync()).Should().NotContain(token).And.NotContain("RedisConnectionException");
    }
}
