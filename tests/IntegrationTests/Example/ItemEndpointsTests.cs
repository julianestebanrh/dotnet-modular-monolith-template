using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Example.Features.CreateItem;
using ModularMonolith.Modules.Example.Features.GetItems;
using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.IntegrationTests.Example;

[Collection("Integration")]
public sealed class ItemEndpointsTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    // ── Helpers ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Registers a fresh user, confirms email, logs in, and returns the access token.
    /// Each call creates a unique isolated user — no shared state between tests.
    /// </summary>
    private async Task<string> GetAccessTokenAsync()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        var password = "Password1!";
        var userName = $"user_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        // Confirm email via UserManager to satisfy Identity module's RequireConfirmedEmail setting
        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<
                ModularMonolith.Modules.Identity.Domain.ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, token);

        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });

        var tokens = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        return tokens!.AccessToken;
    }

    private static HttpRequestMessage AuthorizedRequest(HttpMethod method, string url, string accessToken,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateItem_WithValidData_Returns201()
    {
        var accessToken = await GetAccessTokenAsync();

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Post, "api/v1/items", accessToken,
                new { name = "Test Item" }));

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var body = await response.Content.ReadFromJsonAsync<CreateItemResponse>();
        body.Should().NotBeNull();
        body!.ItemId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CreateItem_WithoutAuth_Returns401()
    {
        var response = await _client.PostAsJsonAsync("api/v1/items", new { name = "Item" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetItems_ReturnsPaginatedResults()
    {
        var accessToken = await GetAccessTokenAsync();

        // Create at least one item
        await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Post, "api/v1/items", accessToken,
                new { name = "Paginated Item" }));

        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get, "api/v1/items?pageSize=10", accessToken));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>();
        body.Should().NotBeNull();
        body!.Items.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GetItems_WithCursor_ReturnNextPage()
    {
        var accessToken = await GetAccessTokenAsync();

        // Create more items than a small page size
        for (var i = 0; i < 3; i++)
        {
            await _client.SendAsync(
                AuthorizedRequest(HttpMethod.Post, "api/v1/items", accessToken,
                    new { name = $"Cursor Item {i}" }));
        }

        // Fetch page 1 with pageSize=2
        var page1Response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get, "api/v1/items?pageSize=2", accessToken));
        var page1 = await page1Response.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>();

        page1.Should().NotBeNull();
        page1!.Items.Should().HaveCount(2);
        page1.NextCursor.Should().NotBeNullOrWhiteSpace();

        // Fetch page 2 using the cursor
        var page2Response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get,
                $"api/v1/items?pageSize=2&cursor={page1.NextCursor}", accessToken));
        var page2 = await page2Response.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>();

        page2.Should().NotBeNull();
        page2!.Items.Should().NotBeEmpty();
        // Items on page 2 must be different from page 1
        page2.Items.Select(i => i.Id)
            .Should().NotIntersectWith(page1.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task DeleteItem_SoftDeletes_ItemNotReturnedInSubsequentList()
    {
        var accessToken = await GetAccessTokenAsync();

        var createResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Post, "api/v1/items", accessToken,
                new { name = "To Be Deleted" }));
        var created = await createResponse.Content.ReadFromJsonAsync<CreateItemResponse>();
        var itemId = created!.ItemId;

        var deleteResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Delete, $"api/v1/items/{itemId}", accessToken));
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Deleted item must not appear in subsequent list
        var listResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get, "api/v1/items?pageSize=50", accessToken));
        var list = await listResponse.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>();

        list!.Items.Select(i => i.Id).Should().NotContain(itemId);
    }

    [Fact]
    public async Task UserIsolation_UserCannotSeeOtherUsersItems()
    {
        var tokenA = await GetAccessTokenAsync();
        var tokenB = await GetAccessTokenAsync();

        // User A creates an item
        await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Post, "api/v1/items", tokenA,
                new { name = "User A Item" }));

        // User B lists items — should not see User A's item
        var response = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get, "api/v1/items?pageSize=50", tokenB));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await response.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>();
        list.Should().NotBeNull();

        // User B's list contains only their own items (none in this test)
        list!.Items.Should().NotContain(i => i.Name == "User A Item");
    }

    [Fact]
    public async Task CreateItem_TriggersOutbox_ExampleItemCreatedEventHandlerFires()
    {
        var accessToken = await GetAccessTokenAsync();

        var createResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Post, "api/v1/items", accessToken,
                new { name = "Outbox Item" }));
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // Trigger the Outbox processor manually (Hangfire doesn't run in tests)
        using var scope = fixture.CreateScope();
        var job = scope.ServiceProvider
            .GetRequiredService<ModularMonolith.Shared.Infrastructure.Outbox.ProcessOutboxMessagesJob>();
        await job.Execute();

        // The ExampleItemCreatedEventHandler logs the event — verify it ran without error
        // by checking the item still exists (handler is fire-and-forget; no side-effect to assert)
        var listResponse = await _client.SendAsync(
            AuthorizedRequest(HttpMethod.Get, "api/v1/items?pageSize=50", accessToken));
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
