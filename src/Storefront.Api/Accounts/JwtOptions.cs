using System.ComponentModel.DataAnnotations;

namespace Storefront.Api.Accounts;

/// <summary>Bound from the "Jwt" configuration section (options pattern).</summary>
public class JwtOptions
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "storefront";
    public string Audience { get; set; } = "storefront";

    /// <summary>HMAC-SHA256 key, at least 32 characters. user-secrets locally, Key Vault on Azure (Jwt--SigningKey).</summary>
    [Required, MinLength(32)]
    public string SigningKey { get; set; } = "";

    [Range(1, 60)]
    public int AccessTokenMinutes { get; set; } = 15;

    [Range(1, 90)]
    public int RefreshTokenDays { get; set; } = 14;

    /// <summary>
    /// A token rotated less than this many seconds ago is rejected quietly instead of being treated as stolen.
    /// Two tabs (or React StrictMode) refreshing with the same cookie at the same moment is normal, not an attack.
    /// </summary>
    [Range(0, 300)]
    public int RefreshReuseGraceSeconds { get; set; } = 30;
}

/// <summary>The first admin, created by <see cref="AdminSeeder"/> when no admin exists yet.</summary>
public class AdminOptions
{
    public const string Section = "Admin";
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string DisplayName { get; set; } = "Admin";
}
