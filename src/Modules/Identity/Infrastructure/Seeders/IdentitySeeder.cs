using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Shared.Application.Constants;

namespace ModularMonolith.Modules.Identity.Infrastructure.Seeders;

/// <summary>
/// Seeds roles and (in Development only) a dev admin user.
/// Called during app startup before serving requests.
/// </summary>
public sealed partial class IdentitySeeder(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    IWebHostEnvironment env,
    IConfiguration configuration,
    ILogger<IdentitySeeder> logger,
    TimeProvider timeProvider)
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Created role {Role}")]
    private partial void LogRoleCreated(string role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to create role {Role}: {Errors}")]
    private partial void LogRoleCreateFailed(string role, string errors);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded permission claim '{Permission}' on role {Role}")]
    private partial void LogPermissionClaimSeeded(string permission, string role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DevAdmin credentials not configured. Set DevAdmin:Email and DevAdmin:Password in User Secrets.")]
    private partial void LogDevAdminNotConfigured();

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to create dev admin: {Errors}")]
    private partial void LogDevAdminCreateFailed(string errors);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dev admin user created: {Email}")]
    private partial void LogDevAdminCreated(string email);

    public async Task SeedAsync()
    {
        await SeedRolesAsync();

        if (env.IsDevelopment())
            await SeedDevAdminAsync();
    }

    private async Task SeedRolesAsync()
    {
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                var result = await roleManager.CreateAsync(new IdentityRole<Guid>(role));
                if (result.Succeeded)
                    LogRoleCreated(role);
                else
                    LogRoleCreateFailed(role,
                        string.Join(", ", result.Errors.Select(e => e.Description)));
            }

            if (!RolePermissions.Mapping.TryGetValue(role, out var permissions))
                continue;

            var identityRole = await roleManager.FindByNameAsync(role);
            if (identityRole is null) continue;

            // Safe with several replicas seeding at once even though this is read-before-write: AddClaimAsync also
            // updates the role row, whose ConcurrencyStamp makes the losing writer's whole save (claim included)
            // fail, so a claim is never inserted twice. Keep seeding on RoleManager (IdentitySeederConcurrencyTests).
            var existingClaims = await roleManager.GetClaimsAsync(identityRole);

            foreach (var permission in permissions)
            {
                var alreadyExists = existingClaims.Any(c => c.Type == "permissions" && c.Value == permission);
                if (!alreadyExists)
                {
                    await roleManager.AddClaimAsync(identityRole, new Claim("permissions", permission));
                    LogPermissionClaimSeeded(permission, role);
                }
            }
        }
    }

    private async Task SeedDevAdminAsync()
    {
        var adminEmail = configuration["DevAdmin:Email"];
        var adminPassword = configuration["DevAdmin:Password"];
        var adminUserName = configuration["DevAdmin:UserName"] ?? "admin";

        if (string.IsNullOrEmpty(adminEmail) || string.IsNullOrEmpty(adminPassword))
        {
            LogDevAdminNotConfigured();
            return;
        }

        var existing = await userManager.FindByEmailAsync(adminEmail);
        if (existing is not null)
            return;

        var admin = ApplicationUser.Create(adminEmail, adminUserName, timeProvider.GetUtcNow().UtcDateTime);
        admin.EmailConfirmed = true;

        var result = await userManager.CreateAsync(admin, adminPassword);
        if (!result.Succeeded)
        {
            LogDevAdminCreateFailed(string.Join(", ", result.Errors.Select(e => e.Description)));
            return;
        }

        await userManager.AddToRoleAsync(admin, Roles.Admin);
        LogDevAdminCreated(adminEmail);
    }
}
