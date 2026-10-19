using System.Net;
using System.Net.Http.Headers;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace ModularMonolith.IntegrationTests.Api;

/// <summary>
/// Verifies Hangfire dashboard authorization behavior.
/// Tests use synthetic JWTs to isolate the filter logic from the full auth flow.
/// REQ-HF-AUTH-04, REQ-HF-AUTH-05, REQ-HF-AUTH-06
/// </summary>
[Collection("Integration")]
public sealed class HangfireDashboardAuthTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task GetHangfire_WithNoAuthHeader_Returns401Or302()
    {
        // REQ-HF-AUTH-04: anonymous access must be rejected
        var response = await _client.GetAsync("/hangfire");

        // Hangfire redirects to its own login page (302) when unauthenticated;
        // alternatively the JWT middleware may return 401 before Hangfire runs.
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task GetHangfire_WithAdminRoleJwt_Returns200()
    {
        // REQ-HF-AUTH-06: admin JWT grants access
        var adminToken = fixture.GenerateAdminToken();

        var request = new HttpRequestMessage(HttpMethod.Get, "/hangfire");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var response = await _client.SendAsync(request);

        // The body is included so an intermittent 500 leaves evidence of its cause.
        response.StatusCode.Should().Be(HttpStatusCode.OK, because: await DescribeAsync(response));
    }

    private async Task<string> DescribeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        return $"body: {(body.Length > 2000 ? body[..2000] : body)}\nserver errors: {fixture.ServerErrors.Describe()}";
    }

    [Fact]
    public async Task GetHangfire_WithPermissionsOnlyJwt_Returns401Or403()
    {
        // REQ-HF-AUTH-05: a JWT with permissions but no ClaimTypes.Role = "Admin" must be rejected
        using var scope = fixture.CreateScope();
        var jwtService = scope.ServiceProvider.GetRequiredService<IJwtService>();

        // Generate a token with permissions but explicitly NO roles
        var nonAdminToken = jwtService.GenerateAccessToken(
            Guid.NewGuid(),
            $"nonadmin_{Guid.NewGuid():N}@example.com",
            permissions: ["items:manage"],
            roles: null);

        var request = new HttpRequestMessage(HttpMethod.Get, "/hangfire");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", nonAdminToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }
}
