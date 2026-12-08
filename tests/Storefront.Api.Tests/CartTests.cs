using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Carts;
using Storefront.Api.Controllers;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>
/// The cart endpoints, one or more tests per spec rule. Every test uses a new guest or a new customer,
/// and only reads stock, so the catalog and inventory tests never see these carts.
/// Seeded stock in MAIN: BAG-TOTE-OLV 9 ($64), SHT-FLN-M-RED 20 ($49), SHT-FLN-L-GRN 4, JKT-CNV-L-BRN 0; VST-OLD-M is on an inactive product.
/// </summary>
[Collection("api")]
public class CartTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _client = api.Client();

    /// <summary>One browser: remembers the guest cookie and/or a token, like the web app would.</summary>
    private sealed class Shopper(HttpClient client)
    {
        public string? CartCookie;
        public string? Token;
        public HttpResponseMessage? Last;

        public async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body = null)
        {
            var req = new HttpRequestMessage(method, url);
            if (body is not null) req.Content = JsonContent.Create(body);
            if (CartCookie is not null) req.Headers.Add("Cookie", CartCookie);
            if (Token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            Last = await client.SendAsync(req);
            if (Last.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.FirstOrDefault(c => c.StartsWith(CartController.GuestCookie + "=")) is { } set)
                CartCookie = set.Split(';')[0] is var pair && pair.EndsWith('=') ? null : pair; // an empty value means "deleted"
            return Last;
        }

        public async Task<CartDto> Cart() => await Ok(await Send(HttpMethod.Get, "/api/cart"));

        public async Task<CartDto> Add(string sku, int quantity = 1) => await Ok(await Send(HttpMethod.Post, "/api/cart/items", new { sku, quantity }));

        public static async Task<CartDto> Ok(HttpResponseMessage res)
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return (await res.Content.ReadFromJsonAsync<CartDto>(Json))!;
        }
    }

    private Shopper Guest() => new(_client);

    private async Task<(Shopper Shopper, string Email)> Customer()
    {
        var email = $"cart-{Guid.NewGuid():N}@example.com";
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "correct-horse", displayName = "Cart" });
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        return (new Shopper(_client) { Token = auth.AccessToken }, email);
    }

    /// <summary>
    /// Records compare their properties with Equals, but a List inside is compared by reference,
    /// so two carts with the same lines aren't "equal". Compare the parts instead.
    /// </summary>
    private static void SameCart(CartDto expected, CartDto actual)
    {
        Assert.Equal(expected.Items, actual.Items); // compares element by element; each line is a record without lists
        Assert.Equal((expected.ItemCount, expected.Subtotal, expected.HasProblems), (actual.ItemCount, actual.Subtotal, actual.HasProblems));
    }

    private static async Task<string?> Title(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<ProblemDetails>())?.Title;

    // ---- rule 1: guests get a cart through an HttpOnly cookie ----

    [Fact]
    public async Task A_new_guest_has_an_empty_cart_and_no_cookie()
    {
        var guest = Guest();
        SameCart(CartDto.Empty, await guest.Cart());
        Assert.Null(guest.CartCookie);
    }

    [Fact]
    public async Task The_first_add_creates_a_guest_cart_with_a_locked_down_cookie()
    {
        var guest = Guest();
        var cart = await guest.Add("BAG-TOTE-OLV", 2);

        var line = Assert.Single(cart.Items);
        Assert.Equal(("BAG-TOTE-OLV", "Waxed Canvas Tote", 64m, 2, 128m, (CartProblem?)null), (line.Sku, line.ProductName, line.UnitPrice, line.Quantity, line.LineTotal, line.Problem));
        Assert.Equal((2, 128m, false), (cart.ItemCount, cart.Subtotal, cart.HasProblems));

        var setCookie = guest.Last!.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("sf_cart=")).ToLowerInvariant();
        Assert.Contains("httponly", setCookie);
        Assert.Contains("secure", setCookie);
        Assert.Contains("samesite=strict", setCookie);
        Assert.Contains("path=/api", setCookie);

        // the cookie brings the same cart back
        SameCart(cart, await guest.Cart());
    }

    // ---- rule 2: one line per variant ----

    [Fact]
    public async Task Adding_the_same_variant_again_adds_to_its_line()
    {
        var guest = Guest();
        await guest.Add("SHT-FLN-M-RED", 2);
        var cart = await guest.Add("SHT-FLN-M-RED", 3);
        Assert.Equal(5, Assert.Single(cart.Items).Quantity);
    }

    // ---- rule 3: 1 to 10 per line ----

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(11)]
    public async Task Adding_a_quantity_outside_1_to_10_is_a_400(int quantity)
    {
        var res = await Guest().Send(HttpMethod.Post, "/api/cart/items", new { sku = "SHT-FLN-M-RED", quantity });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task A_line_never_goes_over_10()
    {
        var guest = Guest();
        await guest.Add("SHT-FLN-M-RED", 6);
        var res = await guest.Send(HttpMethod.Post, "/api/cart/items", new { sku = "SHT-FLN-M-RED", quantity = 5 });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("A cart line holds at most 10. You already have 6 of SHT-FLN-M-RED.", await Title(res));
    }

    // ---- rules 4 and 5: available stock, sellable products ----

    [Fact]
    public async Task You_can_not_add_more_than_is_available()
    {
        var guest = Guest();
        var tooMany = await guest.Send(HttpMethod.Post, "/api/cart/items", new { sku = "SHT-FLN-L-GRN", quantity = 5 });
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        Assert.Equal("Only 4 of SHT-FLN-L-GRN available.", await Title(tooMany));

        var soldOut = await guest.Send(HttpMethod.Post, "/api/cart/items", new { sku = "JKT-CNV-L-BRN", quantity = 1 });
        Assert.Equal("JKT-CNV-L-BRN is out of stock.", await Title(soldOut));
        Assert.Empty((await guest.Cart()).Items);
    }

    [Fact]
    public async Task Adding_does_not_reserve_stock()
    {
        await Guest().Add("SHT-FLN-L-GRN", 4);
        // a second shopper can still add all 4: reserving happens at checkout
        Assert.Equal(4, Assert.Single((await Guest().Add("SHT-FLN-L-GRN", 4)).Items).Quantity);
    }

    [Theory]
    [InlineData("VST-OLD-M")]  // product no longer sold
    [InlineData("NO-SUCH-SKU")]
    public async Task Only_variants_for_sale_can_be_added(string sku)
    {
        var res = await Guest().Send(HttpMethod.Post, "/api/cart/items", new { sku, quantity = 1 });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    // ---- changing, removing, clearing ----

    [Fact]
    public async Task Setting_a_quantity_changes_the_line_and_zero_removes_it()
    {
        var guest = Guest();
        await guest.Add("SHT-FLN-M-RED", 1);
        await guest.Add("BAG-TOTE-OLV", 1);

        var cart = await Shopper.Ok(await guest.Send(HttpMethod.Put, "/api/cart/items/SHT-FLN-M-RED", new { quantity = 4 }));
        Assert.Equal(4, cart.Items.Single(l => l.Sku == "SHT-FLN-M-RED").Quantity);

        cart = await Shopper.Ok(await guest.Send(HttpMethod.Put, "/api/cart/items/SHT-FLN-M-RED", new { quantity = 0 }));
        Assert.Equal(["BAG-TOTE-OLV"], cart.Items.Select(l => l.Sku));
    }

    [Fact]
    public async Task Setting_a_quantity_checks_stock_and_the_line_must_exist()
    {
        var guest = Guest();
        await guest.Add("SHT-FLN-L-GRN", 1);
        Assert.Equal(HttpStatusCode.Conflict, (await guest.Send(HttpMethod.Put, "/api/cart/items/SHT-FLN-L-GRN", new { quantity = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.Send(HttpMethod.Put, "/api/cart/items/SHT-FLN-L-GRN", new { quantity = 11 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Send(HttpMethod.Put, "/api/cart/items/BAG-TOTE-OLV", new { quantity = 1 })).StatusCode);
    }

    [Fact]
    public async Task Removing_is_idempotent_and_clearing_empties_the_cart()
    {
        var guest = Guest();
        await guest.Add("SHT-FLN-M-RED", 1);
        await guest.Add("BAG-TOTE-OLV", 1);

        var once = await Shopper.Ok(await guest.Send(HttpMethod.Delete, "/api/cart/items/BAG-TOTE-OLV"));
        var twice = await Shopper.Ok(await guest.Send(HttpMethod.Delete, "/api/cart/items/BAG-TOTE-OLV"));
        Assert.Equal(["SHT-FLN-M-RED"], twice.Items.Select(l => l.Sku));
        SameCart(once, twice);

        Assert.Empty((await Shopper.Ok(await guest.Send(HttpMethod.Delete, "/api/cart"))).Items);
        Assert.Empty((await guest.Cart()).Items);
    }

    // ---- rule 10: your own cart only ----

    [Fact]
    public async Task A_cookie_that_matches_no_cart_gets_a_fresh_one()
    {
        var guest = Guest();
        guest.CartCookie = $"sf_cart={Guid.NewGuid()}";
        Assert.Empty((await guest.Cart()).Items);

        var stale = guest.CartCookie;
        await guest.Add("BAG-TOTE-OLV");
        Assert.NotEqual(stale, guest.CartCookie); // a new cart, with its own id

        guest.CartCookie = "sf_cart=not-a-guid";
        Assert.Empty((await guest.Cart()).Items);
    }

    [Fact]
    public async Task A_guest_cookie_can_not_open_a_customers_cart()
    {
        var (customer, _) = await Customer();
        await customer.Add("BAG-TOTE-OLV", 3);

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        var customerCartId = await db.Carts.Where(c => c.UserId != null).OrderByDescending(c => c.CreatedAt).Select(c => c.Id).FirstAsync();

        var thief = Guest();
        thief.CartCookie = $"sf_cart={customerCartId}";
        Assert.Empty((await thief.Cart()).Items);
    }

    [Fact]
    public async Task A_customers_cart_follows_them_to_another_device()
    {
        var (phone, email) = await Customer();
        await phone.Add("SHT-FLN-M-RED", 2);
        Assert.Null(phone.CartCookie); // customers don't need the guest cookie

        var login = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "correct-horse" });
        var laptop = new Shopper(_client) { Token = (await login.Content.ReadFromJsonAsync<AuthResponse>())!.AccessToken };
        Assert.Equal(2, Assert.Single((await laptop.Cart()).Items).Quantity);
    }

    [Fact]
    public async Task An_invalid_token_is_a_401_not_a_guest_cart()
    {
        var shopper = new Shopper(_client) { Token = "expired-or-made-up" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await shopper.Send(HttpMethod.Get, "/api/cart")).StatusCode);
    }

    // ---- rule 9: merging on sign-in ----

    [Fact]
    public async Task Signing_in_combines_the_guest_cart_into_the_account_cart()
    {
        var (customer, email) = await Customer();
        await customer.Add("SHT-FLN-M-RED", 3);

        var guest = Guest();
        await guest.Add("SHT-FLN-M-RED", 9);
        await guest.Add("BAG-TOTE-OLV", 1);

        var login = await guest.Send(HttpMethod.Post, "/api/auth/login", new { email, password = "correct-horse" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.Equal(["SHT-FLN-M-RED: kept 10 of the 12 from both carts (10 is the most per line)."], auth.CartNotes);
        Assert.Null(guest.CartCookie); // the guest cookie was deleted

        guest.Token = auth.AccessToken;
        var cart = await guest.Cart();
        Assert.Equal([("SHT-FLN-M-RED", 10), ("BAG-TOTE-OLV", 1)], cart.Items.Select(l => (l.Sku, l.Quantity)));
    }

    [Fact]
    public async Task Registering_keeps_the_guest_cart_and_deletes_the_guest_copy()
    {
        var guest = Guest();
        await guest.Add("BAG-TOTE-OLV", 2);
        var guestCartId = Guid.Parse(guest.CartCookie!.Split('=')[1]);

        var reg = await guest.Send(HttpMethod.Post, "/api/auth/register", new { email = $"cart-{Guid.NewGuid():N}@example.com", password = "correct-horse", displayName = "New" });
        var auth = (await reg.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.Null(auth.CartNotes);

        guest.Token = auth.AccessToken;
        Assert.Equal(2, Assert.Single((await guest.Cart()).Items).Quantity);

        using var scope = api.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<StoreDbContext>().Carts.AnyAsync(c => c.Id == guestCartId));
    }
}
