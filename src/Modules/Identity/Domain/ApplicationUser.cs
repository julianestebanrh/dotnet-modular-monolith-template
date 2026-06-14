using Microsoft.AspNetCore.Identity;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Identity.Domain;

public sealed class ApplicationUser : IdentityUser<Guid>, IAuditable
{
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    // Required by EF Core for materialization
    private ApplicationUser() { }

    public static ApplicationUser Create(string email, string userName, DateTime utcNow)
    {
        return new ApplicationUser
        {
            Id = Guid.NewGuid(),
            Email = email,
            UserName = userName,
            CreatedAt = utcNow
        };
    }
}
