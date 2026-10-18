using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using NSubstitute;

namespace ModularMonolith.UnitTests.Identity;

public sealed class IdentityTokenProviderTests
{
    [Fact]
    public void Defaults_UseSeparateProvidersWithFifteenAndSixtyMinuteLifespans()
    {
        using var services = CreateServices().BuildServiceProvider();
        var settings = services.GetRequiredService<IOptions<IdentityTokenSettings>>().Value;
        settings.EmailConfirmationMinutes.Should().Be(15);
        settings.PasswordResetMinutes.Should().Be(60);
        AssertProviderWiring(services, 15, 60);
    }

    [Theory]
    [InlineData(5, 120)]
    [InlineData(1, 1440)]
    [InlineData(1440, 1)]
    public void ConfigurationOverrides_ApplyToBothProviders(int confirmationMinutes, int resetMinutes)
    {
        using var services = CreateServices(new Dictionary<string, string?>
        {
            ["IdentityTokens:EmailConfirmationMinutes"] = confirmationMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["IdentityTokens:PasswordResetMinutes"] = resetMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }).BuildServiceProvider();

        var settings = services.GetRequiredService<IOptions<IdentityTokenSettings>>().Value;
        settings.EmailConfirmationMinutes.Should().Be(confirmationMinutes);
        settings.PasswordResetMinutes.Should().Be(resetMinutes);
        services.GetRequiredService<IStartupValidator>().Validate();
        AssertProviderWiring(services, confirmationMinutes, resetMinutes);
    }

    [Theory]
    [InlineData("EmailConfirmationMinutes", 0)]
    [InlineData("EmailConfirmationMinutes", -1)]
    [InlineData("EmailConfirmationMinutes", 1441)]
    [InlineData("PasswordResetMinutes", 0)]
    [InlineData("PasswordResetMinutes", -1)]
    [InlineData("PasswordResetMinutes", 1441)]
    public void InvalidLifespans_FailStartupValidation(string setting, int minutes)
    {
        using var services = CreateServices(new Dictionary<string, string?>
        {
            [$"IdentityTokens:{setting}"] = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }).BuildServiceProvider();

        var validateStartup = () => services.GetRequiredService<IStartupValidator>().Validate();

        validateStartup.Should().Throw<OptionsValidationException>()
            .WithMessage($"*IdentityTokens:{setting}*between 1 and 1440*");
    }

    [Fact]
    public async Task ConfirmationToken_ExpiresIndependentlyOfPasswordResetToken()
    {
        var registrations = CreateServices();
        // Override only the provider's options: production configuration remains whole minutes.
        registrations.PostConfigure<EmailConfirmationTokenProviderOptions>(options =>
            options.TokenLifespan = TimeSpan.FromSeconds(1));
        using var services = registrations.BuildServiceProvider();
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = CreateUser();
        var confirmationToken = await manager.GenerateEmailConfirmationTokenAsync(user);
        var resetToken = await manager.GeneratePasswordResetTokenAsync(user);

        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, confirmationToken)).Should().BeTrue();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, resetToken)).Should().BeTrue();

        await Task.Delay(TimeSpan.FromMilliseconds(1100));

        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, confirmationToken)).Should().BeFalse();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, resetToken)).Should().BeTrue();
        user.EmailConfirmed.Should().BeFalse();
        user.AccessFailedCount.Should().Be(0);
    }

    [Fact]
    public async Task Tokens_RemainBoundToTheirPurposeUserAndSecurityStamp()
    {
        using var services = CreateServices().BuildServiceProvider();
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = CreateUser();
        var otherUser = CreateUser();
        var confirmationToken = await manager.GenerateEmailConfirmationTokenAsync(user);
        var resetToken = await manager.GeneratePasswordResetTokenAsync(user);

        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, confirmationToken)).Should().BeTrue();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, resetToken)).Should().BeTrue();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, confirmationToken)).Should().BeFalse();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, resetToken)).Should().BeFalse();
        (await manager.VerifyUserTokenAsync(otherUser, manager.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, confirmationToken)).Should().BeFalse();
        (await manager.VerifyUserTokenAsync(otherUser, manager.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, resetToken)).Should().BeFalse();

        user.SecurityStamp = Guid.NewGuid().ToString();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, confirmationToken)).Should().BeFalse();
        (await manager.VerifyUserTokenAsync(user, manager.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, resetToken)).Should().BeFalse();
    }

    [Fact]
    public void IdentitySecurityPolicy_RemainsUnchanged()
    {
        using var services = CreateServices().BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<IdentityOptions>>().Value;
        options.SignIn.RequireConfirmedEmail.Should().BeTrue();
        options.User.RequireUniqueEmail.Should().BeTrue();
        options.Lockout.MaxFailedAccessAttempts.Should().Be(5);
        options.Lockout.DefaultLockoutTimeSpan.Should().Be(TimeSpan.FromMinutes(15));
        options.Lockout.AllowedForNewUsers.Should().BeTrue();
        options.Password.RequireDigit.Should().BeTrue();
        options.Password.RequireUppercase.Should().BeTrue();
        options.Password.RequiredLength.Should().Be(8);
        options.Tokens.ChangeEmailTokenProvider.Should().Be(TokenOptions.DefaultProvider);
        options.Tokens.ChangePhoneNumberTokenProvider.Should().Be(TokenOptions.DefaultPhoneProvider);
        options.Tokens.AuthenticatorTokenProvider.Should().Be(TokenOptions.DefaultAuthenticatorProvider);
    }

    private static void AssertProviderWiring(IServiceProvider services, int confirmationMinutes, int resetMinutes)
    {
        var options = services.GetRequiredService<IOptions<IdentityOptions>>().Value;
        options.Tokens.EmailConfirmationTokenProvider.Should().Be(EmailConfirmationTokenProvider.ProviderName)
            .And.NotBe(TokenOptions.DefaultProvider);
        options.Tokens.PasswordResetTokenProvider.Should().Be(TokenOptions.DefaultProvider);
        options.Tokens.ProviderMap[options.Tokens.EmailConfirmationTokenProvider].ProviderType
            .Should().Be<EmailConfirmationTokenProvider>();
        options.Tokens.ProviderMap[options.Tokens.PasswordResetTokenProvider].ProviderType
            .Should().Be<DataProtectorTokenProvider<ApplicationUser>>();
        services.GetRequiredService<IOptions<EmailConfirmationTokenProviderOptions>>().Value.TokenLifespan
            .Should().Be(TimeSpan.FromMinutes(confirmationMinutes));
        services.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan
            .Should().Be(TimeSpan.FromMinutes(resetMinutes));
    }

    private static ApplicationUser CreateUser()
    {
        var email = $"token-{Guid.NewGuid():N}@example.com";
        var user = ApplicationUser.Create(email, email, DateTime.UtcNow);
        user.SecurityStamp = Guid.NewGuid().ToString();
        return user;
    }

    private static ServiceCollection CreateServices(Dictionary<string, string?>? overrides = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["JwtSettings:Secret"] = "test-only-signing-key-at-least-32-bytes",
            ["JwtSettings:Issuer"] = "tests",
            ["JwtSettings:Audience"] = "tests",
            ["AppSettings:BaseUrl"] = "https://example.com"
        }).AddInMemoryCollection(overrides ?? []).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(Environments.Development);
        services.AddSingleton(environment);
        // Ephemeral keys ensure this test never writes a key ring to the filesystem.
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddIdentityModule(configuration);
        var store = Substitute.For<IUserSecurityStampStore<ApplicationUser>>();
        store.GetUserIdAsync(Arg.Any<ApplicationUser>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<ApplicationUser>().Id.ToString());
        store.GetSecurityStampAsync(Arg.Any<ApplicationUser>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<ApplicationUser>().SecurityStamp);
        services.Replace(ServiceDescriptor.Scoped<IUserStore<ApplicationUser>>(_ => store));
        return services;
    }
}
