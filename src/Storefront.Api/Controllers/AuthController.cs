using Microsoft.AspNetCore.RateLimiting;
using Storefront.Api.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Storefront.Api.Accounts;
using Storefront.Api.Carts;

namespace Storefront.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(AccountService accounts, CartService carts, IOptions<JwtOptions> jwt) : ControllerBase
{
    public const string RefreshCookie = "sf_refresh";

    [HttpPost("register")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        var (auth, refresh) = await accounts.RegisterAsync(req, ct);
        SetRefreshCookie(refresh);
        return StatusCode(StatusCodes.Status201Created, await WithGuestCartAsync(auth, ct));
    }

    [HttpPost("login")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        var (auth, refresh) = await accounts.LoginAsync(req, ct);
        SetRefreshCookie(refresh);
        return await WithGuestCartAsync(auth, ct);
    }

    [HttpPost("refresh")]
    // not rate-limited: every page load calls it, and it needs an unguessable HttpOnly cookie, so there's nothing to guess
    public async Task<ActionResult<AuthResponse>> Refresh(CancellationToken ct)
    {
        if (Request.Cookies[RefreshCookie] is not { } raw)
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Not signed in.");
        if (await accounts.RefreshAsync(raw, ct) is not { } result)
        {
            ClearRefreshCookie();
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Your session ended. Sign in again.");
        }
        SetRefreshCookie(result.RefreshToken);
        return result.Auth;
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (Request.Cookies[RefreshCookie] is { } raw) await accounts.LogoutAsync(raw, ct);
        ClearRefreshCookie();
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me() =>
        await accounts.GetUserAsync(User.Id()) is { } user ? user : Unauthorized();

    /// <summary>
    /// If this browser had a guest cart, move it into the account's cart and forget the guest cookie.
    /// `with` copies the record and changes one property; records are immutable, like a TS spread `{ ...auth, cartNotes }`.
    /// </summary>
    private async Task<AuthResponse> WithGuestCartAsync(AuthResponse auth, CancellationToken ct)
    {
        if (CartController.GuestCartId(Request) is not { } guestCartId) return auth;
        var notes = await carts.MergeGuestCartAsync(guestCartId, auth.User.Id, ct);
        CartController.ClearGuestCookie(Response);
        return notes.Count == 0 ? auth : auth with { CartNotes = notes };
    }

    // HttpOnly: JavaScript can't read it. Secure: HTTPS only (browsers allow http://localhost).
    // SameSite=Strict: never sent from other sites. Path: only sent to the auth endpoints.
    private CookieOptions CookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/api/auth",
        Expires = expires,
    };

    private void SetRefreshCookie(string raw) =>
        Response.Cookies.Append(RefreshCookie, raw, CookieOptions(DateTimeOffset.UtcNow.AddDays(jwt.Value.RefreshTokenDays)));

    private void ClearRefreshCookie() => Response.Cookies.Delete(RefreshCookie, CookieOptions(null));
}
