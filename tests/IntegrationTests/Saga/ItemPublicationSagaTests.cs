using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Example.Domain.Enums;
using ModularMonolith.Modules.Example.Features.CreateItem;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.IntegrationTests.Saga;

[Collection("Integration")]
public sealed class ItemPublicationSagaTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    private const string SagaType = "example.item-publication";

    // ── Helpers ────────────────────────────────────────────────────────────────

    private async Task<(string Email, string AccessToken)> RegisterConfirmAndLoginAsync()
    {
        var email = $"saga_{Guid.NewGuid():N}@example.com";
        var password = "Password1!";
        var userName = $"sagauser_{Guid.NewGuid():N}";

        await _client.PostAsJsonAsync("api/v1/auth/register", new { email, password, userName });

        using var scope = fixture.CreateScope();
        var userManager = scope.ServiceProvider
            .GetRequiredService<UserManager<ModularMonolith.Modules.Identity.Domain.ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
        await userManager.ConfirmEmailAsync(user!, token);

        var loginResponse = await _client.PostAsJsonAsync("api/v1/auth/login",
            new { email, password });
        var tokens = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;
        return (email, tokens.AccessToken);
    }

    private static HttpRequestMessage AuthorizedPost(string url, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private async Task<Guid> CreateItemAsync(string accessToken)
    {
        var response = await _client.SendAsync(
            AuthorizedPost("api/v1/items", accessToken, new { name = $"Saga Item {Guid.NewGuid():N}" }));
        response.EnsureSuccessStatusCode();
        var body = (await response.Content.ReadFromJsonAsync<CreateItemResponse>())!;
        return body.ItemId;
    }

    private async Task TriggerModuleOutboxAsync()
    {
        using var scope = fixture.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<ProcessOutboxMessagesJob>();
        await job.Execute();
    }

    private async Task TriggerSagaOutboxAsync()
    {
        using var scope = fixture.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<ProcessSagaOutboxJob>();
        await job.Execute();
    }

    private async Task TriggerSagaTimeoutAsync()
    {
        using var scope = fixture.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<SagaTimeoutJob>();
        await job.Execute();
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PublishItem_ForwardPath_ItemPublished_SagaCompleted()
    {
        // Arrange
        var (email, accessToken) = await RegisterConfirmAndLoginAsync();
        var itemId = await CreateItemAsync(accessToken);
        fixture.ClearEmails();

        // Act — POST /api/v1/items/{id}/publish
        var publishResponse = await _client.SendAsync(
            AuthorizedPost($"api/v1/items/{itemId}/publish", accessToken));

        publishResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Step 1: ProcessOutboxMessagesJob dispatches ItemPublicationStartedEvent
        //         → ItemPublicationStartedSagaHandler → creates saga + queues NotifyItemUnderReviewEvent to saga outbox
        await TriggerModuleOutboxAsync();

        // Step 2: ProcessSagaOutboxJob dispatches NotifyItemUnderReviewEvent
        //         → NotifyItemUnderReviewEventHandler → sends email + queues ItemPublicationEmailSentEvent to Notifications outbox
        await TriggerSagaOutboxAsync();

        // Step 3: ProcessOutboxMessagesJob dispatches ItemPublicationEmailSentEvent (from Notifications outbox)
        //         → ItemPublicationEmailSentSagaHandler → advances saga + queues PublishItemRequestedEvent to saga outbox
        await TriggerModuleOutboxAsync();

        // Step 4: ProcessSagaOutboxJob dispatches PublishItemRequestedEvent
        //         → PublishItemRequestedEventHandler → Item.Publish() + saga.Complete()
        await TriggerSagaOutboxAsync();

        // Assert — item is Published
        using var assertScope = fixture.CreateScope();
        var exampleDb = assertScope.ServiceProvider.GetRequiredService<ExampleModuleDbContext>();
        var item = await exampleDb.Items
            .IgnoreQueryFilters(["UserIsolation", "SoftDelete"])
            .FirstOrDefaultAsync(i => i.Id.Value == itemId);

        item.Should().NotBeNull();
        item!.Status.Should().Be(ItemStatus.Published);

        // Assert — saga is Completed
        var sagaDb = assertScope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
        var saga = await sagaDb.SagaInstances
            .FirstOrDefaultAsync(s => s.CorrelationId == itemId && s.SagaType == SagaType);

        saga.Should().NotBeNull();
        saga!.Status.Should().Be(SagaStatus.Completed);

        // Assert — email was sent
        fixture.SentEmails.Should().ContainSingle(e =>
            e.To == email && e.Subject.Contains("under review", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PublishItem_Timeout_SagaCompensates_ItemRolledBack()
    {
        // Arrange
        var (_, accessToken) = await RegisterConfirmAndLoginAsync();
        var itemId = await CreateItemAsync(accessToken);

        var publishResponse = await _client.SendAsync(
            AuthorizedPost($"api/v1/items/{itemId}/publish", accessToken));
        publishResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Step 1: Create the saga
        await TriggerModuleOutboxAsync();

        // Force deadline to the past directly in DB using parameterized query
        using (var setupScope = fixture.CreateScope())
        {
            var setupSagaDb = setupScope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
#pragma warning disable EF1002 // itemId is a Guid (not user input) — safe to interpolate
            await setupSagaDb.Database.ExecuteSqlRawAsync(
                $"UPDATE saga.saga_instances SET deadline_utc = NOW() - INTERVAL '1 hour' WHERE correlation_id = '{itemId}'");
#pragma warning restore EF1002
        }

        // Step 2: SagaTimeoutJob detects expired saga → transitions Running→Compensating + queues ItemPublicationCancelledEvent
        await TriggerSagaTimeoutAsync();

        // Step 3: ProcessSagaOutboxJob dispatches ItemPublicationCancelledEvent
        //         → ItemPublicationCancelledEventHandler → Item.RollbackToDraft() + saga.MarkFailed()
        await TriggerSagaOutboxAsync();

        // Assert — item rolled back to Active
        using var assertScope = fixture.CreateScope();
        var exampleDb = assertScope.ServiceProvider.GetRequiredService<ExampleModuleDbContext>();
        var item = await exampleDb.Items
            .IgnoreQueryFilters(["UserIsolation", "SoftDelete"])
            .FirstOrDefaultAsync(i => i.Id.Value == itemId);

        item.Should().NotBeNull();
        item!.Status.Should().Be(ItemStatus.Active);

        // Assert — saga is Failed
        var timeoutSagaDb = assertScope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
        var saga = await timeoutSagaDb.SagaInstances
            .FirstOrDefaultAsync(s => s.CorrelationId == itemId && s.SagaType == SagaType);

        saga.Should().NotBeNull();
        saga!.Status.Should().Be(SagaStatus.Failed);
    }

    [Fact]
    public async Task SagaHandler_Dedup_HandlerRunsExactlyOnce()
    {
        // Arrange
        var (email, accessToken) = await RegisterConfirmAndLoginAsync();
        var itemId = await CreateItemAsync(accessToken);
        fixture.ClearEmails();

        var publishResponse = await _client.SendAsync(
            AuthorizedPost($"api/v1/items/{itemId}/publish", accessToken));
        publishResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Run step 1 — creates saga + queues NotifyItemUnderReviewEvent
        await TriggerModuleOutboxAsync();

        // Run ProcessSagaOutboxJob TWICE for the same NotifyItemUnderReviewEvent
        await TriggerSagaOutboxAsync();
        await TriggerSagaOutboxAsync();

        // Assert — email sent exactly once (InboxService dedup prevents second dispatch)
        fixture.SentEmails.Should()
            .ContainSingle(e => e.To == email,
                because: "the handler must be deduplicated by InboxService even when the job runs twice");
    }

    [Fact]
    public async Task SaveAsync_AtomicStateAndOutboxMessage()
    {
        // Arrange
        var (_, accessToken) = await RegisterConfirmAndLoginAsync();
        var itemId = await CreateItemAsync(accessToken);

        var publishResponse = await _client.SendAsync(
            AuthorizedPost($"api/v1/items/{itemId}/publish", accessToken));
        publishResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Only run step 1: ItemPublicationStartedSagaHandler creates SagaInstance + SagaOutboxMessage atomically
        await TriggerModuleOutboxAsync();

        // Assert — both rows exist in a single SaveChangesAsync call
        using var scope = fixture.CreateScope();
        var sagaDb = scope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();

        var saga = await sagaDb.SagaInstances
            .FirstOrDefaultAsync(s => s.CorrelationId == itemId && s.SagaType == SagaType);

        saga.Should().NotBeNull();
        saga!.CurrentStep.Should().Be("AwaitingEmail");
        saga.Status.Should().Be(SagaStatus.Running);

        var pendingMessages = await sagaDb.SagaOutboxMessages
            .Where(m => m.SagaId == saga.Id && m.ProcessedOnUtc == null)
            .ToListAsync();

        pendingMessages.Should().ContainSingle(
            because: "SaveAsync<TEvent> must commit the SagaInstance update and SagaOutboxMessage insert atomically");

        pendingMessages[0].Type.Should().Be("notifications.item-under-review");
    }

    [Fact]
    public async Task PublishItem_DeadlineDetected_SagaMovesToCompensating()
    {
        // Arrange
        var (_, accessToken) = await RegisterConfirmAndLoginAsync();
        var itemId = await CreateItemAsync(accessToken);

        var publishResponse = await _client.SendAsync(
            AuthorizedPost($"api/v1/items/{itemId}/publish", accessToken));
        publishResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Create saga
        await TriggerModuleOutboxAsync();

        // Manipulate deadline to the past using parameterized query
        using (var deadlineScope = fixture.CreateScope())
        {
            var deadlineSagaDb = deadlineScope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
#pragma warning disable EF1002 // itemId is a Guid (not user input) — safe to interpolate
            await deadlineSagaDb.Database.ExecuteSqlRawAsync(
                $"UPDATE saga.saga_instances SET deadline_utc = NOW() - INTERVAL '1 hour' WHERE correlation_id = '{itemId}'");
#pragma warning restore EF1002
        }

        // SagaTimeoutJob: Running → Compensating, queues ItemPublicationCancelledEvent
        await TriggerSagaTimeoutAsync();

        // Assert — saga is now Compensating
        using var assertScope = fixture.CreateScope();
        var assertSagaDb = assertScope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
        var saga = await assertSagaDb.SagaInstances
            .FirstOrDefaultAsync(s => s.CorrelationId == itemId && s.SagaType == SagaType);

        saga.Should().NotBeNull();
        saga!.Status.Should().Be(SagaStatus.Compensating);

        // Verify compensation event was queued
        var compensationMsg = await assertSagaDb.SagaOutboxMessages
            .FirstOrDefaultAsync(m => m.SagaId == saga.Id && m.ProcessedOnUtc == null);

        compensationMsg.Should().NotBeNull();
        compensationMsg!.Type.Should().Be("example.item-publication-cancelled");
    }
}
