using System.Net;
using System.Net.Http.Json;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

[Collection("MiddlewareBehaviour.AuthAccountRateLimited")]
public sealed class ResendConfirmationRateLimitTests(AuthAccountRateLimitedFixture fixture)
{
    [Fact]
    public async Task Resend_SameNormalizedEmailAcrossForwardedIps_SharesBucket_ButOtherEmailDoesNot()
    {
        using var client = fixture.Client;
        var email = $"resend_{Guid.NewGuid():N}@example.com";
        for (var i = 0; i < 3; i++)
        {
            using var response = await PostAsync(client, i == 1 ? email.ToUpperInvariant() : email, $"203.0.113.{110 + i}");
            response.StatusCode.Should().Be(HttpStatusCode.NoContent);
            response.Headers.GetValues("X-Test-RemoteIp").Should().Equal($"203.0.113.{110 + i}");
            (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        }

        using var blocked = await PostAsync(client, email, "203.0.113.199");
        blocked.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        using var otherAccount = await PostAsync(client, $"other_{Guid.NewGuid():N}@example.com", "203.0.113.199");
        otherAccount.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await otherAccount.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string email, string ip)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/resend-confirmation")
        {
            Content = JsonContent.Create(new { email })
        };
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", ip);
        return await client.SendAsync(request);
    }
}
