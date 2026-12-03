using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class ResendConfirmationTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Resend_UnknownConfirmedAndUnconfirmed_ReturnIdenticalEmptyResponses()
    {
        var unknown = NewEmail();
        var confirmed = await CreateUserAsync(confirmed: true);
        var unconfirmed = await CreateUserAsync(confirmed: false);
        using var unknownResponse = await ResendAsync(unknown);
        using var confirmedResponse = await ResendAsync(confirmed.Email!);
        using var unconfirmedResponse = await ResendAsync(unconfirmed.Email!);

        foreach (var response in new[] { unknownResponse, confirmedResponse, unconfirmedResponse })
        {
            response.StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
            response.Content.Headers.Should().BeEquivalentTo(unknownResponse.Content.Headers);
            foreach (var header in new[] { "X-Content-Type-Options", "X-Frame-Options", "Referrer-Policy",
                         "Content-Security-Policy", "Content-Security-Policy-Report-Only",
                         "Strict-Transport-Security", "api-supported-versions", "Location", "Set-Cookie", "Retry-After" })
            {
                HeaderValues(response, header).Should().Equal(HeaderValues(unknownResponse, header));
            }
        }

        (await MessagesAsync(unknown)).Should().BeEmpty();
        (await MessagesAsync(confirmed.Email!)).Should().BeEmpty();
        (await MessagesAsync(unconfirmed.Email!)).Should().ContainSingle()
            .Which.Type.Should().Be("identity.email-confirmation-requested");
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("confirmed")]
    [InlineData("anonymized")]
    public async Task Resend_IneligibleUser_DoesNotCreateMessagesOrChangeAccount(string state)
    {
        var user = state == "unknown" ? null : await CreateUserAsync(state == "confirmed", state == "anonymized");
        var email = user?.Email ?? NewEmail();
        var before = await MessagesAsync(email);

        using var response = await ResendAsync(email);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        (await MessagesAsync(email)).Should().BeEquivalentTo(before);
        await TriggerOutboxAsync();
        fixture.SentEmails.Should().NotContain(message => message.To == email);

        using var scope = fixture.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var stored = await manager.FindByEmailAsync(email);
        if (user is null)
        {
            stored.Should().BeNull();
        }
        else
        {
            stored.Should().NotBeNull();
            stored!.EmailConfirmed.Should().Be(user.EmailConfirmed);
            // Postgres keeps microseconds while DateTime keeps 100 ns ticks on Linux.
            if (user.AnonymizedAt is { } anonymizedAt)
                stored.AnonymizedAt.Should().BeCloseTo(anonymizedAt, TimeSpan.FromMilliseconds(1));
            else
                stored.AnonymizedAt.Should().BeNull();
            stored.AccessFailedCount.Should().Be(user.AccessFailedCount);
            stored.SecurityStamp.Should().Be(user.SecurityStamp);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resend_RegisteredUser_EncryptsAndRedactsNewMessage_ThenNewOrOldLinkWorks(bool useOldLink)
    {
        var email = NewEmail();
        const string password = "Password1!";
        using var registration = await fixture.Client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName = $"resend_{Guid.NewGuid():N}" });
        registration.StatusCode.Should().Be(HttpStatusCode.Created);
        var originalMessages = await MessagesAsync(email);
        originalMessages.Should().HaveCount(2);
        await DrainAsync(originalMessages);
        var originalEmails = fixture.SentEmails.Where(message => message.To == email).ToList();
        var oldLink = ConfirmationLink(originalEmails.First().TextBody);

        using var beforeConfirmation = await fixture.Client.PostAsJsonAsync("api/v1/auth/login", new { email, password });
        beforeConfirmation.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await beforeConfirmation.Content.ReadAsStringAsync()).Should().Contain("Identity.InvalidCredentials");

        using var response = await ResendAsync(email);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        var newMessage = (await MessagesAsync(email)).Where(message => originalMessages.All(old => old.Id != message.Id))
            .Should().ContainSingle().Subject;
        newMessage.Type.Should().Be("identity.email-confirmation-requested");
        newMessage.ProcessedOnUtc.Should().BeNull();
        using (var payload = JsonDocument.Parse(newMessage.Content))
            payload.RootElement.GetProperty("ConfirmationToken").GetString().Should().StartWith("enc:v1:");

        await DrainAsync([newMessage]);
        await PollHelper.WaitUntilAsync(
            () => Task.FromResult(fixture.SentEmails.Count(message => message.To == email) == originalEmails.Count + 1),
            timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
        // FakeEmailSender uses ConcurrentBag: enumeration order is not delivery order.
        var resentEmail = fixture.SentEmails.Single(message => message.To == email && !originalEmails.Contains(message));
        var newLink = ConfirmationLink(resentEmail.TextBody);
        (newLink != oldLink).Should().BeTrue("resending generates a fresh confirmation token");
        var query = QueryHelpers.ParseQuery(new Uri(newLink).Query);
        var token = query["token"].ToString();
        token.Should().NotBeNullOrWhiteSpace();
        newMessage.Content.Should().NotContain(token);
        using (var scope = fixture.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await manager.FindByEmailAsync(email))!;
            user.AccessFailedCount.Should().Be(0);
            user.EmailConfirmed.Should().BeFalse();
            // Issuing a new token does not invalidate the previous token or rotate the security stamp.
            var oldToken = QueryHelpers.ParseQuery(new Uri(oldLink).Query)["token"].ToString();
            (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.EmailConfirmationTokenProvider,
                UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, oldToken)).Should().BeTrue();
        }

        var processed = (await MessagesAsync(email)).Single(message => message.Id == newMessage.Id);
        using (var payload = JsonDocument.Parse(processed.Content))
            payload.RootElement.GetProperty("ConfirmationToken").GetString().Should().Be("[redacted]");
        processed.Content.Should().NotContain(token).And.NotContain("enc:v1:");
        processed.Error.Should().BeNull();
        processed.RetryCount.Should().Be(0);

        var chosenLink = new Uri(useOldLink ? oldLink : newLink);
        // Email links use the frontend /auth path; send their query to the versioned API,
        // matching AuthEndpointsTests.OutboxFlow_Register_Confirm_Login_FullLoop.
        using var confirmation = await fixture.Client.GetAsync($"api/v1/auth/confirm-email{chosenLink.Query}");
        confirmation.StatusCode.Should().Be(HttpStatusCode.OK);
        using var login = await fixture.Client.PostAsJsonAsync("api/v1/auth/login", new { email, password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var credentials = await login.Content.ReadFromJsonAsync<LoginResponse>();
        credentials!.AccessToken.Should().NotBeNullOrWhiteSpace();
        credentials.RefreshToken.Should().NotBeNullOrWhiteSpace();

        using var afterConfirmed = await ResendAsync(email);
        afterConfirmed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await MessagesAsync(email)).Should().HaveCount(originalMessages.Count + 1);
        await TriggerOutboxAsync();
        fixture.SentEmails.Count(message => message.To == email).Should().Be(originalEmails.Count + 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    public async Task Resend_InvalidEmail_ReturnsEmpty204WithoutCreatingMessages(string email)
    {
        var before = await MessagesAsync(email);
        using var response = await ResendAsync(email);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        (await MessagesAsync(email)).Should().BeEquivalentTo(before);
    }

    private Task<HttpResponseMessage> ResendAsync(string email) =>
        fixture.Client.PostAsJsonAsync("api/v1/auth/resend-confirmation", new { email });

    private static string NewEmail() => $"resend_{Guid.NewGuid():N}@example.com";

    private async Task<ApplicationUser> CreateUserAsync(bool confirmed, bool anonymized = false)
    {
        using var scope = fixture.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = NewEmail();
        var user = ApplicationUser.Create(email, $"resend_{Guid.NewGuid():N}", TimeProvider.System.GetUtcNow().UtcDateTime);
        user.EmailConfirmed = confirmed;
        if (anonymized)
            user.Anonymize(TimeProvider.System.GetUtcNow().UtcDateTime);
        (await manager.CreateAsync(user, "Password1!")).Succeeded.Should().BeTrue();
        return user;
    }

    private async Task<List<OutboxMessage>> MessagesAsync(string email)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        return await db.OutboxMessages
            .FromSqlInterpolated($"SELECT * FROM identity.outbox_messages WHERE content ->> 'Email' = {email}")
            .AsNoTracking().ToListAsync();
    }

    private async Task DrainAsync(List<OutboxMessage> messages)
    {
        var ids = messages.Select(message => message.Id).ToList();
        await PollHelper.WaitUntilAsync(async () =>
        {
            await TriggerOutboxAsync();
            using var scope = fixture.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            return await db.OutboxMessages.AsNoTracking().Where(message => ids.Contains(message.Id))
                .AllAsync(message => message.ProcessedOnUtc != null);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private async Task TriggerOutboxAsync()
    {
        using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();
    }

    private static string ConfirmationLink(string body) => body.Split('\n')
        .Single(line => line.StartsWith("http", StringComparison.Ordinal)
            && line.Contains("/auth/confirm-email?", StringComparison.Ordinal)).Trim();

    private static IEnumerable<string> HeaderValues(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values : [];
}
