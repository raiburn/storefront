using Microsoft.AspNetCore.Identity;

namespace Storefront.Api.Data;

/// <summary>
/// A customer or staff account. IdentityUser already has Id, Email, UserName, PasswordHash,
/// lockout fields and more; we only add what the store needs.
/// </summary>
public class AppUser : IdentityUser
{
    public required string DisplayName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<RefreshToken> RefreshTokens { get; set; } = [];
}

public static class AppRoles
{
    public const string Customer = "Customer";
    public const string Admin = "Admin";
}

/// <summary>
/// One refresh token. Only its SHA-256 hash is stored, so a database leak doesn't hand out logins.
/// Rotated on every use: the old row gets RevokedAt and points at its replacement.
/// </summary>
public class RefreshToken
{
    public int Id { get; set; }
    public required string UserId { get; set; }
    public AppUser User { get; set; } = null!;
    public required string TokenHash { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public int? ReplacedById { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}
