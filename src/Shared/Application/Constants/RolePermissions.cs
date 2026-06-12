namespace ModularMonolith.Shared.Application.Constants;

public static class RolePermissions
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Mapping =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [Roles.Admin] = [Permissions.Items.Manage, Permissions.Users.Manage, Permissions.Profile.Manage],
            [Roles.User]  = [Permissions.Items.Manage, Permissions.Profile.Manage],
        };
}
