namespace ModularMonolith.Shared.Application.Constants;

public static class Roles
{
    public const string Admin = "Admin";
    public const string User  = "User";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string> { Admin, User };
}
