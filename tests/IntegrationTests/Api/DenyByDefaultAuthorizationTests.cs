using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;

namespace ModularMonolith.IntegrationTests.Api;

/// <summary>
/// Authorization is deny-by-default: an endpoint that forgets <c>RequireAuthorization</c> requires an authenticated
/// user anyway, and the anonymous surface is an explicit, reviewed list. Adding a public endpoint means adding it to
/// <see cref="ExpectedAnonymousRoutes"/> in the same change.
/// </summary>
[Collection("Integration")]
public sealed class DenyByDefaultAuthorizationTests(IntegrationTestFixture fixture)
{
    // Every AllowAnonymous route in the default template. Development-only tooling (OpenAPI, Scalar) is listed too
    // because the fixture runs in Development; it is not mapped at all in other environments.
    private static readonly string[] ExpectedAnonymousRoutes =
    [
        "/health/live",
        "/health/ready",
        "/openapi/{documentName}.json",
        "/scalar/v1/*",
        "api/v{version:apiVersion}/auth/confirm-email",
        "api/v{version:apiVersion}/auth/forgot-password",
        "api/v{version:apiVersion}/auth/login",
        "api/v{version:apiVersion}/auth/refresh",
        "api/v{version:apiVersion}/auth/register",
        "api/v{version:apiVersion}/auth/resend-confirmation",
        "api/v{version:apiVersion}/auth/reset-password",
    ];

    [Fact]
    public async Task FallbackPolicy_RequiresAnAuthenticatedUser()
    {
        var provider = fixture.Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        var fallback = await provider.GetFallbackPolicyAsync();

        fallback.Should().NotBeNull("an endpoint without authorization metadata must not be public");
        fallback!.Requirements.Should().ContainSingle()
            .Which.Should().BeOfType<Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement>();
    }

    [Fact]
    public void AnonymousSurface_IsExactlyTheReviewedList()
    {
        var anonymous = Endpoints()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => Normalize(endpoint.RoutePattern.RawText!))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        anonymous.Should().BeEquivalentTo(ExpectedAnonymousRoutes.Select(Normalize),
            "every new public endpoint is reviewed and listed in ExpectedAnonymousRoutes");
    }

    [Fact]
    public async Task UnmatchedRoute_IsRejectedForAnonymousCallers()
    {
        var response = await fixture.Client.GetAsync($"/api/v1/not-a-route-{Guid.NewGuid():N}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UnmatchedRoute_IsStillNotFoundForAuthenticatedCallers()
    {
        using var scope = fixture.CreateScope();
        var token = scope.ServiceProvider.GetRequiredService<IJwtService>()
            .GenerateAccessToken(Guid.NewGuid(), $"fallback-{Guid.NewGuid():N}@test.com", []);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/not-a-route-{Guid.NewGuid():N}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await fixture.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/openapi/v1.json")]
    public async Task ProbesAndDevelopmentTooling_StayAnonymous(string path)
    {
        var response = await fixture.Client.GetAsync(path);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized).And.NotBe(HttpStatusCode.Forbidden);
    }

    private IEnumerable<RouteEndpoint> Endpoints() =>
        fixture.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    // Scalar maps its UI and static assets as several routes under one prefix; review them as one entry.
    private static string Normalize(string route)
    {
        var trimmed = route.TrimStart('/');
        return trimmed.StartsWith("scalar/v1/", StringComparison.Ordinal) ? "scalar/v1/*" : trimmed;
    }
}
