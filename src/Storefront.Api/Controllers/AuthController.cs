using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Storefront.Api.Accounts;

namespace Storefront.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(AccountService accounts, IOptions<JwtOptions> jwt) : ControllerBase
{
    public const string RefreshCookie = "sf_refresh";

    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        var (auth, refresh) = await accounts.RegisterAsync(req, ct);
        SetRefreshCookie(refresh);
        return StatusCode(StatusCodes.Status201Created, auth);
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        var (auth, refresh) = await accounts.LoginAsync(req, ct);
        SetRefreshCookie(refresh);
        return auth;
    }

    [HttpPost("refresh")]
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
        await accounts.GetUserAsync(User.FindFirstValue(JwtRegisteredClaimNames.Sub)!) is { } user ? user : Unauthorized();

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
