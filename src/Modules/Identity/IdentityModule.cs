using System.IdentityModel.Tokens.Jwt;
using Hangfire;
using ModularMonolith.Modules.Identity.Infrastructure.Jobs;
using System.Security.Claims;
using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Features.AdminDeleteUser;
using ModularMonolith.Modules.Identity.Features.ConfirmEmail;
using ModularMonolith.Modules.Identity.Features.DeleteAccount;
using ModularMonolith.Modules.Identity.Features.ExportUserData;
using ModularMonolith.Modules.Identity.Features.ForgotPassword;
using ModularMonolith.Modules.Identity.Features.GetCurrentUser;
using ModularMonolith.Modules.Identity.Features.Login;
using ModularMonolith.Modules.Identity.Features.Logout;
using ModularMonolith.Modules.Identity.Features.RefreshToken;
using ModularMonolith.Modules.Identity.Features.Register;
using ModularMonolith.Modules.Identity.Features.ResetPassword;
using ModularMonolith.Modules.Identity.Features.ResendConfirmation;
using ModularMonolith.Modules.Identity.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ErrorOr;

namespace ModularMonolith.Modules.Identity;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Bind JWT settings — Secret MUST come from User Secrets or env var, never appsettings.json
        // ValidateOnStart: fail fast at startup instead of obscurely on the first login.
        // HS256 requires a key of at least 256 bits (32 bytes).
        services.AddOptions<JwtSettings>()
            .Bind(configuration.GetSection("JwtSettings"))
            .Validate(
                s => !string.IsNullOrWhiteSpace(s.Secret) && Encoding.UTF8.GetByteCount(s.Secret) >= 32,
                "JwtSettings:Secret is missing or shorter than 32 bytes. Set it via 'dotnet user-secrets set \"JwtSettings:Secret\" ...' (dev) or the JwtSettings__Secret env var (prod).")
            .Validate(
                s => s.PreviousSecrets.Length <= 5
                     && s.PreviousSecrets.All(p => Encoding.UTF8.GetByteCount(p ?? string.Empty) >= 32 && p != s.Secret)
                     && s.PreviousSecrets.Distinct(StringComparer.Ordinal).Count() == s.PreviousSecrets.Length,
                "JwtSettings:PreviousSecrets accepts at most 5 distinct secrets of at least 32 bytes, none equal to JwtSettings:Secret.")
            .Validate(
                s => !string.IsNullOrWhiteSpace(s.Issuer) && !string.IsNullOrWhiteSpace(s.Audience),
                "JwtSettings:Issuer and JwtSettings:Audience must be configured.")
            .Validate(
                s => s.AccessTokenMinutes > 0 && s.RefreshTokenDays > 0,
                "JwtSettings:AccessTokenMinutes and JwtSettings:RefreshTokenDays must be positive.")
            .ValidateOnStart();

        // Independent token lifetimes — reject invalid configuration before accepting requests.
        services.AddOptions<IdentityTokenSettings>()
            .Bind(configuration.GetSection("IdentityTokens"))
            .Validate(
                s => s.EmailConfirmationMinutes is >= 1 and <= 1440,
                "IdentityTokens:EmailConfirmationMinutes must be between 1 and 1440 minutes.")
            .Validate(
                s => s.PasswordResetMinutes is >= 1 and <= 1440,
                "IdentityTokens:PasswordResetMinutes must be between 1 and 1440 minutes.")
            .ValidateOnStart();

        services.AddOptions<EmailConfirmationTokenProviderOptions>()
            .Configure<IOptions<IdentityTokenSettings>>((options, settings) =>
                options.TokenLifespan = TimeSpan.FromMinutes(settings.Value.EmailConfirmationMinutes));
        services.AddOptions<DataProtectionTokenProviderOptions>()
            .Configure<IOptions<IdentityTokenSettings>>((options, settings) =>
                options.TokenLifespan = TimeSpan.FromMinutes(settings.Value.PasswordResetMinutes));

        // Bind app-level settings — BaseUrl used to build email confirmation and password-reset links
        services.AddOptions<AppSettings>()
            .Bind(configuration.GetSection("AppSettings"))
            .Validate(
                s => !string.IsNullOrWhiteSpace(s.BaseUrl),
                "AppSettings:BaseUrl must be configured. Set it in appsettings.{Environment}.json or as an env var.")
            .Validate<IHostEnvironment>(
                (s, env) => AppSettingsSchemeValidator.IsValidHttpsInProduction(s, env),
                "AppSettings:BaseUrl must use the https:// scheme in Production — password-reset and email-confirmation links must never be sent over plaintext HTTP. " +
                "Set AppSettings__BaseUrl (or the AppSettings:BaseUrl JSON key) to an https:// URL in appsettings.Production.json or via environment variables.")
            .ValidateOnStart();

        // DbContext — wires the ConvertDomainEventsToOutboxMessagesInterceptor so Outbox participation works
        services.AddDbContext<IdentityModuleDbContext>((sp, options) =>
        {
            options.UseNpgsql(
                       configuration.GetConnectionString("appdb"),
                       npgsql => npgsql.EnableRetryOnFailure())
                   .UseSnakeCaseNamingConvention();
            options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>());
        });

        // CRITICAL: forward IOutboxContext to Identity's DbContext so both Outbox jobs discover it
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<IdentityModuleDbContext>());

        // ASP.NET Identity
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Tokens.EmailConfirmationTokenProvider = EmailConfirmationTokenProvider.ProviderName;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Lockout.AllowedForNewUsers = true;
                options.SignIn.RequireConfirmedEmail = true;
                options.User.RequireUniqueEmail = true;
                options.Password.RequireDigit = true;
                options.Password.RequireUppercase = true;
                options.Password.RequiredLength = 8;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<IdentityModuleDbContext>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<EmailConfirmationTokenProvider>(EmailConfirmationTokenProvider.ProviderName);

        // Auth services
        services.AddScoped<IJwtService, JwtService>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ICurrentUserService>());

        // Shares the request's Identity DbContext with logout, never captured in bearer options.
        services.AddScoped<ITokenRevocationService, TokenRevocationService>();
        services.AddTransient<CleanupRevokedAccessTokensJob>();

        // Admin port — exposes user list + role data without leaking IdentityModuleDbContext
        services.AddScoped<IUserManagementService, UserManagementService>();

        // IHttpContextAccessor (needed by CurrentUserService + GetCurrentUser query handler)
        services.AddHttpContextAccessor();

        // JWT Bearer authentication — options resolved at runtime so test/env overrides are respected
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtSettings>>((jwtBearerOptions, jwtSettings) =>
            {
                var s = jwtSettings.Value;
                jwtBearerOptions.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = s.Issuer,
                    ValidAudience = s.Audience,
                    // Current key plus any PreviousSecrets kept during a rotation (tokens carry a kid; older
                    // tokens without one are tried against every key).
                    IssuerSigningKeys = JwtSigningKeys.ValidationKeys(s),
                    ClockSkew = TimeSpan.Zero
                };

                // OnTokenValidated runs AFTER issuer/signature/lifetime validation succeed.
                // It is the right hook for the JTI denylist check: we only see a principal
                // when the token itself is otherwise valid, so the only remaining question is
                // "was this token explicitly revoked before its natural expiry?"
                jwtBearerOptions.Events ??= new JwtBearerEvents();
                jwtBearerOptions.Events.OnTokenValidated = async context =>
                {
                    var jti = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Jti);
                    if (string.IsNullOrEmpty(jti))
                    {
                        // Fail-open only for the missing-JTI edge case: signature, issuer,
                        // audience, and lifetime have already been validated. The denylist
                        // is an additional check, not a replacement — a token with no JTI
                        // is still gated by every other validator.
                        return;
                    }

                    var revocationService = context.HttpContext.RequestServices.GetRequiredService<ITokenRevocationService>();
                    var revoked = await revocationService.IsRevokedAsync(jti, context.HttpContext.RequestAborted);
                    if (revoked)
                        context.Fail("Token has been revoked.");
                };
            });

        services.AddAuthorization();

        // Dynamic permission policy provider — creates a policy per "permissions" claim value on demand
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionAuthorizationPolicyProvider>();

        // Validators
        services.AddScoped<IValidator<RegisterCommand>, RegisterCommandValidator>();
        services.AddScoped<IValidator<LoginCommand>, LoginCommandValidator>();
        services.AddScoped<IValidator<ForgotPasswordCommand>, ForgotPasswordCommandValidator>();
        services.AddScoped<IValidator<ResendConfirmationCommand>, ResendConfirmationCommandValidator>();
        services.AddScoped<IValidator<LogoutCommand>, LogoutCommandValidator>();
        services.AddScoped<IValidator<RefreshTokenCommand>, RefreshTokenCommandValidator>();
        services.AddScoped<IValidator<ConfirmEmailCommand>, ConfirmEmailCommandValidator>();
        services.AddScoped<IValidator<ResetPasswordCommand>, ResetPasswordCommandValidator>();
        services.AddScoped<IValidator<DeleteAccountCommand>, DeleteAccountCommandValidator>();
        services.AddScoped<IValidator<AdminDeleteUserCommand>, AdminDeleteUserCommandValidator>();

        // Command handlers
        services.AddCommandHandler<RegisterCommand, RegisterResponse, RegisterCommandHandler>();
        services.AddCommandHandler<LoginCommand, LoginResponse, LoginCommandHandler>();
        services.AddCommandHandler<LogoutCommand, Success, LogoutCommandHandler>();
        services.AddCommandHandler<RefreshTokenCommand, RefreshTokenResponse, RefreshTokenCommandHandler>();
        services.AddCommandHandler<ForgotPasswordCommand, Success, ForgotPasswordCommandHandler>();
        services.AddCommandHandler<ResendConfirmationCommand, Success, ResendConfirmationCommandHandler>();
        services.AddCommandHandler<ResetPasswordCommand, Success, ResetPasswordCommandHandler>();
        services.AddCommandHandler<ConfirmEmailCommand, Success, ConfirmEmailCommandHandler>();
        services.AddCommandHandler<DeleteAccountCommand, Success, DeleteAccountCommandHandler>();
        services.AddCommandHandler<AdminDeleteUserCommand, Success, AdminDeleteUserCommandHandler>();

        // Query handlers
        services.AddQueryHandler<GetCurrentUserQuery, GetCurrentUserResponse, GetCurrentUserQueryHandler>();
        services.AddQueryHandler<ExportUserDataQuery, ExportUserDataResponse, ExportUserDataQueryHandler>();

        // Endpoints
        services.AddEndpoints(typeof(IdentityModule).Assembly);

        // Seeder
        services.AddScoped<IdentitySeeder>();

        return services;
    }

    public static void RegisterIdentityRecurringJobs(IRecurringJobManager manager)
    {
        manager.AddOrUpdate<CleanupRevokedAccessTokensJob>(
            recurringJobId: "cleanup-revoked-access-tokens",
            methodCall: job => job.Execute(),
            cronExpression: Cron.Daily());
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var endpoints = app.ServiceProvider.GetRequiredService<IEnumerable<IEndpoint>>();
        foreach (var endpoint in endpoints)
            endpoint.MapEndpoint(app);
        return app;
    }
}
