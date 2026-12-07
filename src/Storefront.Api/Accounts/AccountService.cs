using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Storefront.Api.Catalog;
using Storefront.Api.Data;

namespace Storefront.Api.Accounts;

/// <summary>Thrown for a rule violation the controller turns into a status code.</summary>
public class AccountException(int status, string message, IDictionary<string, string[]>? errors = null) : Exception(message)
{
    public int Status { get; } = status;
    public IDictionary<string, string[]>? Errors { get; } = errors;
}

/// <summary>Sign-up, sign-in and user administration. UserManager (from Identity) does the hashing and lockout.</summary>
public class AccountService(UserManager<AppUser> users, TokenService tokens, StoreDbContext db)
{
    public const string BadCredentials = "Wrong email or password, or too many attempts. Try again in a few minutes.";

    public async Task<(AuthResponse Auth, string RefreshToken)> RegisterAsync(RegisterRequest req, CancellationToken ct)
    {
        var user = new AppUser { UserName = req.Email.Trim(), Email = req.Email.Trim(), DisplayName = req.DisplayName.Trim() };
        var created = await users.CreateAsync(user, req.Password);
        if (!created.Succeeded)
        {
            if (created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
                throw new AccountException(StatusCodes.Status409Conflict, "An account with this email already exists.");
            throw new AccountException(StatusCodes.Status400BadRequest, "Invalid account details.",
                new Dictionary<string, string[]> { ["password"] = created.Errors.Select(e => e.Description).ToArray() });
        }
        await users.AddToRoleAsync(user, AppRoles.Customer);
        return await SignInAsync(user, ct);
    }

    public async Task<(AuthResponse Auth, string RefreshToken)> LoginAsync(LoginRequest req, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(req.Email.Trim());
        // same answer for "no such email", "wrong password" and "locked", so the response doesn't reveal which emails have accounts
        if (user is null)
            throw new AccountException(StatusCodes.Status401Unauthorized, BadCredentials);
        if (await users.IsLockedOutAsync(user))
            throw new AccountException(StatusCodes.Status401Unauthorized, BadCredentials);

        if (!await users.CheckPasswordAsync(user, req.Password))
        {
            await users.AccessFailedAsync(user); // counts toward lockout
            throw new AccountException(StatusCodes.Status401Unauthorized, BadCredentials);
        }
        await users.ResetAccessFailedCountAsync(user);
        return await SignInAsync(user, ct);
    }

    public async Task<(AuthResponse Auth, string RefreshToken)?> RefreshAsync(string rawRefreshToken, CancellationToken ct)
    {
        var (result, userId, newRaw) = await tokens.RotateAsync(rawRefreshToken, ct);
        if (result != TokenService.RotateResult.Rotated) return null;
        var user = await users.FindByIdAsync(userId!);
        if (user is null) return null;
        return (await AuthFor(user), newRaw!);
    }

    public Task LogoutAsync(string rawRefreshToken, CancellationToken ct) => tokens.RevokeAsync(rawRefreshToken, ct);

    public async Task<UserDto?> GetUserAsync(string id)
    {
        var user = await users.FindByIdAsync(id);
        return user is null ? null : ToDto(user, await users.GetRolesAsync(user));
    }

    public async Task<PagedResult<AdminUserDto>> ListUsersAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.Users.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(u => u.Email!.Contains(term) || u.DisplayName.Contains(term));
        }
        var now = DateTimeOffset.UtcNow;
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderBy(u => u.Email)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.DisplayName,
                u.CreatedAt,
                LockedOut = u.LockoutEnd != null && u.LockoutEnd > now,
                // join through the user-role link table to the role names, in the same SQL query
                Roles = db.UserRoles.Where(ur => ur.UserId == u.Id)
                    .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name!)
                    .OrderBy(n => n).ToList(),
            })
            .ToListAsync(ct);
        var items = rows.Select(r => new AdminUserDto(r.Id, r.Email!, r.DisplayName, r.Roles, r.CreatedAt, r.LockedOut)).ToList();
        return new PagedResult<AdminUserDto>(items, page, pageSize, total);
    }

    public async Task SetAdminAsync(string actingUserId, string userId, bool admin)
    {
        if (!admin && actingUserId == userId)
            throw new AccountException(StatusCodes.Status409Conflict, "You can't remove your own Admin role.");
        var user = await users.FindByIdAsync(userId)
            ?? throw new AccountException(StatusCodes.Status404NotFound, "User not found.");
        var isAdmin = await users.IsInRoleAsync(user, AppRoles.Admin);
        if (admin && !isAdmin) await users.AddToRoleAsync(user, AppRoles.Admin);
        if (!admin && isAdmin) await users.RemoveFromRoleAsync(user, AppRoles.Admin);
    }

    private async Task<(AuthResponse Auth, string RefreshToken)> SignInAsync(AppUser user, CancellationToken ct)
    {
        var (raw, _) = await tokens.IssueRefreshTokenAsync(user.Id, ct);
        return (await AuthFor(user), raw);
    }

    private async Task<AuthResponse> AuthFor(AppUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var (token, expires) = tokens.CreateAccessToken(user, roles);
        return new AuthResponse(token, expires, ToDto(user, roles));
    }

    private static UserDto ToDto(AppUser u, IList<string> roles) => new(u.Id, u.Email!, u.DisplayName, roles.Order().ToList());
}
