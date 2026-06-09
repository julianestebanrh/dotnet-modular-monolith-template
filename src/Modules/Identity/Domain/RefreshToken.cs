using System.Security.Cryptography;
using ModularMonolith.Modules.Identity.Domain.ValueObjects;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Modules.Identity.Domain;

public sealed class RefreshToken : Entity<RefreshTokenId>
{
    public Guid UserId { get; private set; }

    /// <summary>64-byte cryptographically random Base64 string.</summary>
    public string Token { get; private set; } = string.Empty;

    /// <summary>7 days from creation.</summary>
    public DateTime ExpiresAt { get; private set; }

    public DateTime? RevokedAt { get; private set; }

    public bool IsRevoked => RevokedAt.HasValue;
    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsActive => !IsRevoked && !IsExpired;

    /// <summary>Required by EF Core for materialization.</summary>
    private RefreshToken() { }

    public static RefreshToken Create(Guid userId)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

        return new RefreshToken
        {
            Id = RefreshTokenId.New(),
            UserId = userId,
            Token = token,
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        };
    }

    public void Revoke() => RevokedAt = DateTime.UtcNow;
}
