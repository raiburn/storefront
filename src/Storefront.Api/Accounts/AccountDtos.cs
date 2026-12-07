using System.ComponentModel.DataAnnotations;

namespace Storefront.Api.Accounts;

public record RegisterRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required] string Password,
    [Required, MaxLength(100)] string DisplayName);

public record LoginRequest([Required] string Email, [Required] string Password);

public record UserDto(string Id, string Email, string DisplayName, IReadOnlyList<string> Roles);

/// <summary>What sign-in, sign-up and refresh return. The refresh token travels only in the cookie.</summary>
public record AuthResponse(string AccessToken, DateTime ExpiresAt, UserDto User);

public record AdminUserDto(string Id, string Email, string DisplayName, IReadOnlyList<string> Roles, DateTime CreatedAt, bool LockedOut);
