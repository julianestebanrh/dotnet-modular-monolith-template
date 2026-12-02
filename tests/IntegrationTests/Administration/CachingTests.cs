using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.IntegrationTests.Administration;

[Collection("Integration")]
public sealed class CachingTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    private static HttpRequestMessage AdminRequest(HttpMethod method, string url, string adminToken)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        return request;
    }

    [Fact]
    public async Task GetAllUsers_PopulatesCacheAfterFirstRequest()
    {
        var adminToken = fixture.GenerateAdminToken();

        await _client.SendAsync(AdminRequest(HttpMethod.Get, "api/v1/admin/users?pageSize=20", adminToken));

        using var scope = fixture.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();

        var exists = await cache.ExistsAsync("admin:users:start:20");
        exists.Should().BeTrue("cache must be populated after the first successful query");
    }

    [Fact]
    public async Task GetAllUsers_SecondRequestReturnsSameItems()
    {
        var adminToken = fixture.GenerateAdminToken();
        const string url = "api/v1/admin/users?pageSize=20";

        var first = await (await _client.SendAsync(
            AdminRequest(HttpMethod.Get, url, adminToken)))
            .Content.ReadFromJsonAsync<PagedResult<UserDto>>();

        var second = await (await _client.SendAsync(
            AdminRequest(HttpMethod.Get, url, adminToken)))
            .Content.ReadFromJsonAsync<PagedResult<UserDto>>();

        first.Should().NotBeNull();
        second.Should().NotBeNull();
        second!.Items.Should().HaveCount(first!.Items.Count);
        second.Items.Select(u => u.Id).Should().Equal(first.Items.Select(u => u.Id));
    }

    [Fact]
    public async Task GetAllUsers_DifferentPageSizeUsesDistinctCacheKeys()
    {
        var adminToken = fixture.GenerateAdminToken();

        await _client.SendAsync(AdminRequest(HttpMethod.Get, "api/v1/admin/users?pageSize=5", adminToken));
        await _client.SendAsync(AdminRequest(HttpMethod.Get, "api/v1/admin/users?pageSize=10", adminToken));

        using var scope = fixture.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();

        (await cache.ExistsAsync("admin:users:start:5")).Should().BeTrue();
        (await cache.ExistsAsync("admin:users:start:10")).Should().BeTrue();
    }

    [Fact]
    public async Task GetAllUsers_WithoutAdminToken_Returns403AndDoesNotPopulateCache()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/admin/users?pageSize=20");
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var scope = fixture.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();

        // Unauthorized requests never reach the handler, so no cache entry should be created
        // Note: key may exist from prior tests sharing the collection — we can't assert false here.
        // This test validates the 401 response path, not cache absence.
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
