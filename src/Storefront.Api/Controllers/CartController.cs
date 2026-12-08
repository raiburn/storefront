using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Carts;
using Storefront.Api.Common;

namespace Storefront.Api.Controllers;

/// <summary>
/// The shopper's cart. Open to everyone: a signed-in customer is found by their token, a guest by the
/// sf_cart cookie. Every action returns the whole cart.
/// </summary>
[ApiController]
[Route("api/cart")]
[AllowAnonymous]
public class CartController(CartService carts) : ControllerBase
{
    public const string GuestCookie = "sf_cart";
    public const int GuestCookieDays = 30;

    [HttpGet]
    public async Task<ActionResult<CartDto>> Get(CancellationToken ct) =>
        Owner() is { } owner ? await carts.GetAsync(owner, ct) : StaleToken();

    [HttpPost("items")]
    public async Task<ActionResult<CartDto>> Add(AddCartItemRequest req, CancellationToken ct)
    {
        if (Owner() is not { } owner) return StaleToken();
        var result = await carts.AddAsync(owner, req.Sku, req.Quantity, ct);
        if (result.NewGuestCartId is { } id) SetGuestCookie(Response, id);
        return result.Cart;
    }

    [HttpPut("items/{sku}")]
    public async Task<ActionResult<CartDto>> SetQuantity(string sku, SetCartQuantityRequest req, CancellationToken ct) =>
        Owner() is { } owner ? await carts.SetQuantityAsync(owner, sku, req.Quantity, ct) : StaleToken();

    [HttpDelete("items/{sku}")]
    public async Task<ActionResult<CartDto>> Remove(string sku, CancellationToken ct) =>
        Owner() is { } owner ? await carts.RemoveAsync(owner, sku, ct) : StaleToken();

    [HttpDelete]
    public async Task<ActionResult<CartDto>> Clear(CancellationToken ct) =>
        Owner() is { } owner ? await carts.ClearAsync(owner, ct) : StaleToken();

    /// <summary>
    /// Whose cart this request is about, or null when a token was sent but isn't valid (expired):
    /// then we answer 401 so the web app refreshes, instead of quietly showing the guest cart.
    /// </summary>
    private CartOwner? Owner()
    {
        if (User.Identity?.IsAuthenticated == true) return new CartOwner(User.Id(), null);
        if (Request.Headers.Authorization.Count > 0) return null;
        return new CartOwner(null, GuestCartId(Request));
    }

    private ActionResult StaleToken() => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Your session expired.");

    /// <summary>The guest cart id from the cookie, if there is one and it's a Guid. Anything else is ignored.</summary>
    public static Guid? GuestCartId(HttpRequest request) =>
        Guid.TryParse(request.Cookies[GuestCookie], out var id) ? id : null;

    // Same protections as the refresh cookie. Path /api so the auth endpoints see it too (to merge on sign-in).
    private static CookieOptions CookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/api",
        Expires = expires,
    };

    public static void SetGuestCookie(HttpResponse response, Guid id) =>
        response.Cookies.Append(GuestCookie, id.ToString(), CookieOptions(DateTimeOffset.UtcNow.AddDays(GuestCookieDays)));

    public static void ClearGuestCookie(HttpResponse response) => response.Cookies.Delete(GuestCookie, CookieOptions(null));
}
