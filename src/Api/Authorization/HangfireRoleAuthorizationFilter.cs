using Hangfire.Dashboard;

namespace ModularMonolith.Api.Authorization;

/// <summary>
/// Restricts access to the Hangfire dashboard to authenticated users in the specified role.
/// The required role is injected via constructor — no hardcoded credentials.
/// </summary>
public sealed class HangfireRoleAuthorizationFilter(string role) : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();
        return httpContext.User.Identity?.IsAuthenticated == true
            && httpContext.User.IsInRole(role);
    }
}
