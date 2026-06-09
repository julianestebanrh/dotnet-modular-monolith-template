using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Shared.Application.Ports;
#if (ExampleModule)
using ModularMonolith.Modules.Identity.Features.Register;
using ModularMonolith.Modules.Example.Features.CreateItem;
#endif

namespace ModularMonolith.IntegrationTests.Administration;

[Collection("Integration")]
public sealed class AdminEndpointsTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    // ── Helpers ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Registers and confirms a fresh user, then logs in. Returns the access token.
    /// </summary>
    private async Task<string> GetAccessTokenAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<
                ModularMonolith.Modules.Identity.Domain.ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, token);

        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login", new { email, password });
        var tokens = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        return tokens!.AccessToken;
    }

    private static HttpRequestMessage AuthorizedRequest(
        HttpMethod method, string url, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetAllUsers_WithAdminToken_ReturnsUserList()
    {
        // Register two users so the list is non-empty
        await GetAccessTokenAsync();
        await GetAccessTokenAsync();

        var adminToken = fixture.GenerateAdminToken();

        var request = AuthorizedRequest(HttpMethod.Get, "api/v1/admin/users", adminToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var users = await response.Content.ReadFromJsonAsync<IReadOnlyList<UserDto>>();
        users.Should().NotBeNull();
        users.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GetAllUsers_WithRegularUserToken_Returns403()
    {
        // Regular user does not have the "users:manage" permission claim
        var regularToken = await GetAccessTokenAsync();

        var request = AuthorizedRequest(HttpMethod.Get, "api/v1/admin/users", regularToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

#if (ExampleModule)
    [Fact]
    public async Task GetAllItems_WithAdminToken_ReturnsItemsFromAllUsers()
    {
        // User A creates an item
        var tokenA = await GetAccessTokenAsync();
        await _client.SendAsync(AuthorizedRequest(HttpMethod.Post, "api/v1/items", tokenA,
            new { name = "ItemA from UserA" }));

        // User B creates an item
        var tokenB = await GetAccessTokenAsync();
        await _client.SendAsync(AuthorizedRequest(HttpMethod.Post, "api/v1/items", tokenB,
            new { name = "ItemB from UserB" }));

        // Admin sees ALL items (proves IgnoreQueryFilters bypass)
        var adminToken = fixture.GenerateAdminToken();
        var request = AuthorizedRequest(HttpMethod.Get, "api/v1/admin/items", adminToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await response.Content.ReadFromJsonAsync<IReadOnlyList<ItemAdminDto>>();
        items.Should().NotBeNull();
        // At least both items created above must be visible — admin sees across all users
        items!.Count.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task GetAllItems_WithAdminToken_DoesNotReturnSoftDeletedItems()
    {
        // Create an item as a user
        var token = await GetAccessTokenAsync();
        var createResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Post, "api/v1/items", token, new { name = "ToBeDeleted" }));
        createResponse.EnsureSuccessStatusCode();

        var created = await createResponse.Content.ReadFromJsonAsync<CreateItemResponse>();

        // Delete the item
        var deleteResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, $"api/v1/items/{created!.ItemId}", token));
        deleteResponse.EnsureSuccessStatusCode();

        // Admin should NOT see deleted items
        var adminToken = fixture.GenerateAdminToken();
        var request = AuthorizedRequest(HttpMethod.Get, "api/v1/admin/items", adminToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await response.Content.ReadFromJsonAsync<IReadOnlyList<ItemAdminDto>>();
        items.Should().NotBeNull();
        items!.Should().NotContain(i => i.Id == created.ItemId);
    }

    [Fact]
    public async Task GetAllItems_WithRegularUserToken_Returns403()
    {
        // Regular user does not have the "items:manage" permission claim
        var regularToken = await GetAccessTokenAsync();

        var request = AuthorizedRequest(HttpMethod.Get, "api/v1/admin/items", regularToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
#endif
}
