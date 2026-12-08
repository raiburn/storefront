using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Data;

namespace Storefront.Api.Controllers;

/// <summary>User administration. Every action needs a valid token with the Admin role.</summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = AppRoles.Admin)]
public class AdminUsersController(AccountService accounts) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<AdminUserDto>> List(string? search, CancellationToken ct, int page = 1, int pageSize = 20) =>
        accounts.ListUsersAsync(search, page, pageSize, ct);

    [HttpPut("{id}/roles/admin")]
    public async Task<IActionResult> GrantAdmin(string id)
    {
        await accounts.SetAdminAsync(User.Id(), id, admin: true);
        return NoContent();
    }

    [HttpDelete("{id}/roles/admin")]
    public async Task<IActionResult> RemoveAdmin(string id)
    {
        await accounts.SetAdminAsync(User.Id(), id, admin: false);
        return NoContent();
    }
}
