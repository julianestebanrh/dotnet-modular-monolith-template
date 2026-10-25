using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class RefreshTokenConcurrencyTests(IntegrationTestFixture fixture)
{
    private async Task<LoginResponse> NewSessionAsync()
    {
        var email = $"refresh_{Guid.NewGuid():N}@example.com";
        const string password = "Password1!";
        (await fixture.Client.PostAsJsonAsync("api/v1/auth/register",
            new { email, password, userName = $"user_{Guid.NewGuid():N}" })).EnsureSuccessStatusCode();

        using (var scope = fixture.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email);
            await users.ConfirmEmailAsync(user!, await users.GenerateEmailConfirmationTokenAsync(user!));
        }

        var login = await fixture.Client.PostAsJsonAsync("api/v1/auth/login", new { email, password });
        login.EnsureSuccessStatusCode();
        return (await login.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    [Fact]
    public async Task ConcurrentRefreshesOfOneToken_AtMostOneSucceeds()
    {
        var session = await NewSessionAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            fixture.Client.PostAsJsonAsync("api/v1/auth/refresh", new { refreshToken = session.RefreshToken })));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task SavingTheSameRefreshTokenFromTwoContexts_RejectsTheSecondWriter()
    {
        var session = await NewSessionAsync();
        var hash = RefreshToken.HashToken(session.RefreshToken);
        var now = DateTime.UtcNow;

        using var first = fixture.CreateScope();
        using var second = fixture.CreateScope();
        var firstDb = first.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var a = await firstDb.RefreshTokens.SingleAsync(t => t.Token == hash);
        var b = await secondDb.RefreshTokens.SingleAsync(t => t.Token == hash);
        a.Revoke(now);
        b.Revoke(now);
        await firstDb.SaveChangesAsync();

        var act = () => secondDb.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }
}
