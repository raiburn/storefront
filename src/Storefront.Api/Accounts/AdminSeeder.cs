using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Storefront.Api.Data;

namespace Storefront.Api.Accounts;

/// <summary>
/// Creates the first Admin from configuration (Admin:Email, Admin:Password) if no admin exists.
/// Runs on startup in Development, and as a one-off command in production:
///   dotnet Storefront.Api.dll seed-admin
/// so no default password ever ships, and Lambda cold starts don't touch it.
/// </summary>
public class AdminSeeder(UserManager<AppUser> users, IOptions<AdminOptions> options, ILogger<AdminSeeder> log)
{
    public async Task<bool> EnsureAdminAsync()
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Email) || string.IsNullOrWhiteSpace(o.Password))
        {
            log.LogInformation("Admin:Email/Admin:Password not set; no admin seeded");
            return false;
        }
        if ((await users.GetUsersInRoleAsync(AppRoles.Admin)).Count > 0) return false;

        var user = await users.FindByEmailAsync(o.Email);
        if (user is null)
        {
            user = new AppUser { UserName = o.Email, Email = o.Email, DisplayName = o.DisplayName, EmailConfirmed = true };
            var created = await users.CreateAsync(user, o.Password);
            if (!created.Succeeded)
                throw new InvalidOperationException("Couldn't create the admin: " + string.Join("; ", created.Errors.Select(e => e.Description)));
            await users.AddToRoleAsync(user, AppRoles.Customer);
        }
        await users.AddToRoleAsync(user, AppRoles.Admin);
        log.LogInformation("Admin {Email} created", o.Email);
        return true;
    }
}
