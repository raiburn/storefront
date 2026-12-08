using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;
using Storefront.Api.Data;
using Storefront.Api.Orders;
using Storefront.Api.Payments;

namespace Storefront.Api.Tests;

/// <summary>
/// Checkout and orders, one or more tests per spec rule. Each test buys products it creates itself (active, with
/// stock in MAIN and an opening-balance movement), and deactivates them afterwards so the catalog tests never see them.
/// </summary>
[Collection("api")]
public class OrderTests(ApiFactory api) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _client = api.Client();
    private readonly List<int> _products = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        await db.Products.Where(p => _products.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
    }

    // ---- helpers ----

    private FakePaymentGateway Gateway => (FakePaymentGateway)api.Services.GetRequiredService<IPaymentGateway>();

    /// <summary>A new active product with one variant and this many units in MAIN.</summary>
    private async Task<string> Stocked(int onHand, decimal price = 20m)
    {
        var sku = $"ORD-{Guid.NewGuid().ToString("N")[..8]}".ToUpperInvariant();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        var main = await db.Warehouses.SingleAsync(w => w.IsFulfillment);
        var product = new Product
        {
            Name = "Order test " + sku, Slug = sku.ToLowerInvariant(), CategoryId = (await db.Categories.FirstAsync()).Id,
            Variants = [new() { Sku = sku, Name = "One size", Price = price }],
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var variant = product.Variants[0];
        db.InventoryLevels.Add(new InventoryLevel { WarehouseId = main.Id, VariantId = variant.Id, OnHand = onHand });
        // the MAIN ledger must add up to on hand (InventoryDataTests checks it)
        db.StockMovements.Add(new StockMovement { WarehouseId = main.Id, VariantId = variant.Id, Type = MovementType.OpeningBalance, Quantity = onHand, OnHandAfter = onHand, Reason = "Order test stock" });
        await db.SaveChangesAsync();
        _products.Add(product.Id);
        return sku;
    }

    private async Task<(int OnHand, int Reserved)> Stock(string sku)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        return await db.InventoryLevels.Where(l => l.Variant.Sku == sku && l.Warehouse.IsFulfillment)
            .Select(l => ValueTuple.Create(l.OnHand, l.Reserved)).SingleAsync();
    }

    private async Task Change(string sku, Action<ProductVariant> change)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        change(await db.ProductVariants.Include(v => v.Product).Include(v => v.Inventory).SingleAsync(v => v.Sku == sku));
        await db.SaveChangesAsync();
    }

    private static object Address(string fullName = "Ana López") =>
        new { fullName, line1 = "Calle Rosales 12", line2 = (string?)null, city = "Hermosillo", state = "Sonora", postalCode = "83000", country = "Mexico", phone = "+52 662 000 0000" };

    private static object Card(string number = FakePaymentGateway.ApprovedCard) => new { number, expMonth = 12, expYear = DateTime.UtcNow.Year + 2, cvc = "123" };

    private sealed class Customer(HttpClient client, string token)
    {
        public async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body = null, string? key = null)
        {
            var req = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (key is not null) req.Headers.Add(OrderService.IdempotencyHeader, key);
            return await client.SendAsync(req);
        }

        public async Task Add(string sku, int quantity) =>
            Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "/api/cart/items", new { sku, quantity })).StatusCode);

        public async Task<CheckoutQuoteDto> Quote() => (await (await Send(HttpMethod.Get, "/api/checkout/quote")).Content.ReadFromJsonAsync<CheckoutQuoteDto>(Json))!;

        public Task<HttpResponseMessage> Place(decimal expectedTotal, object? card = null, object? address = null, string? key = null) =>
            Send(HttpMethod.Post, "/api/orders", new { address = address ?? Address(), payment = card ?? Card(), expectedTotal }, key ?? Guid.NewGuid().ToString());

        public async Task<OrderDto> PlaceOk(decimal expectedTotal, string? key = null)
        {
            var res = await Place(expectedTotal, key: key);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            return (await res.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        }

        public async Task<T> Get<T>(string url) => (await (await Send(HttpMethod.Get, url)).Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task<Customer> NewCustomer()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email = $"order-{Guid.NewGuid():N}@example.com", password = "correct-horse", displayName = "Buyer" });
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        return new Customer(_client, auth.AccessToken);
    }

    private static async Task<string?> Title(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<ProblemDetails>())?.Title;

    // ---- rule 1: signed-in customers only ----

    [Fact]
    public async Task Checkout_needs_a_signed_in_customer()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/checkout/quote")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/orders", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/orders")).StatusCode);
    }

    // ---- rule 9 and decision 4: totals and shipping ----

    [Fact]
    public async Task An_empty_cart_quotes_nothing_and_cant_be_ordered()
    {
        var me = await NewCustomer();
        var quote = await me.Quote();
        Assert.Equal((0m, 0m, 0m, false), (quote.Subtotal, quote.ShippingCost, quote.Total, quote.CanPlaceOrder));

        var res = await me.Place(0m);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("Your cart is empty.", await Title(res));
    }

    [Theory]
    [InlineData(2, 5)]   // $40: flat $5
    [InlineData(4, 0)]   // $80: free from $75
    public async Task Shipping_is_flat_until_the_free_threshold(int quantity, int shipping)
    {
        var me = await NewCustomer();
        await me.Add(await Stocked(10, price: 20m), quantity);

        var quote = await me.Quote();
        Assert.Equal((20m * quantity, (decimal)shipping, 20m * quantity + shipping, "USD", 75m, true),
            (quote.Subtotal, quote.ShippingCost, quote.Total, quote.Currency, quote.FreeShippingFrom, quote.CanPlaceOrder));
    }

    // ---- rules 4, 5, 8, 10: placing an order ----

    [Fact]
    public async Task Placing_an_order_reserves_stock_charges_and_empties_the_cart()
    {
        var (a, b) = (await Stocked(10, price: 20m), await Stocked(5, price: 12.5m));
        var me = await NewCustomer();
        await me.Add(a, 2);
        await me.Add(b, 1);

        var res = await me.Place(57.5m); // 40 + 12.50 + 5 shipping
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var order = (await res.Content.ReadFromJsonAsync<OrderDto>(Json))!;

        Assert.Matches(@"^SF-\d{6}$", order.Number);
        Assert.Equal($"/api/orders/{order.Number}", res.Headers.Location!.AbsolutePath);
        Assert.Equal((OrderStatus.Paid, 52.5m, 5m, 57.5m, 3, true), (order.Status, order.Subtotal, order.ShippingCost, order.Total, order.ItemCount, order.CanCancel));
        Assert.Equal([(a, 20m, 2, 40m), (b, 12.5m, 1, 12.5m)], order.Lines.Select(l => (l.Sku, l.UnitPrice, l.Quantity, l.LineTotal)));
        Assert.Equal(("Ana López", "Hermosillo"), (order.Address.FullName, order.Address.City));
        Assert.Equal(OrderStatus.Paid, Assert.Single(order.Events).Status);

        // reserved, not yet gone: on hand changes when it ships
        Assert.Equal((10, 2), await Stock(a));
        Assert.Equal((5, 1), await Stock(b));
        Assert.Empty((await me.Quote()).Cart.Items);
        Assert.Single(Gateway.Charges, c => c.Amount == 57.5m && c.Last4 == "4242");
    }

    [Fact]
    public async Task Each_order_gets_the_next_number()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var first = await me.PlaceOk(25m);
        await me.Add(sku, 1);
        var second = await me.PlaceOk(25m);

        Assert.True(int.Parse(second.Number[3..]) > int.Parse(first.Number[3..]));
    }

    // ---- rule 2: problems ----

    [Fact]
    public async Task A_cart_with_a_problem_line_cant_be_ordered()
    {
        var (fine, short_) = (await Stocked(10), await Stocked(5));
        var me = await NewCustomer();
        await me.Add(fine, 1);
        await me.Add(short_, 3);
        await Change(short_, v => v.Inventory.Single().Reserved = 4); // other orders took most of it meanwhile

        var res = await me.Place(65m);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal($"Some items in your cart need attention first: {short_}.", await Title(res));
        Assert.Equal((10, 0), await Stock(fine));
    }

    // ---- rule 3: the total the shopper saw ----

    [Fact]
    public async Task A_price_change_since_the_quote_stops_the_order()
    {
        var sku = await Stocked(10, price: 20m);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var quote = await me.Quote(); // 25.00
        await Change(sku, v => v.Price = 22m);

        var res = await me.Place(quote.Total);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("The total changed to $27.00. Check your order and place it again.", await Title(res));
        Assert.Equal((10, 0), await Stock(sku));
        Assert.Single((await me.Quote()).Cart.Items);
    }

    // ---- rule 6: declined payments ----

    [Theory]
    [InlineData(FakePaymentGateway.DeclinedCard, "Your card was declined.")]
    [InlineData(FakePaymentGateway.InsufficientFundsCard, "Your card has insufficient funds.")]
    [InlineData("5555555555554444", "This is a test store. Use card 4242 4242 4242 4242 (approves) or 4000 0000 0000 0002 (declines).")]
    public async Task A_declined_card_is_a_402_and_nothing_is_kept(string number, string reason)
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 2);

        var res = await me.Place(45m, card: Card(number));
        Assert.Equal(HttpStatusCode.PaymentRequired, res.StatusCode);
        Assert.Equal(reason, await Title(res));
        Assert.Equal((10, 0), await Stock(sku)); // the reservation rolled back
        Assert.Equal(2, (await me.Quote()).Cart.ItemCount);
        Assert.Equal(0, (await me.Get<PagedResult<OrderSummaryDto>>("/api/orders")).TotalCount);
    }

    [Fact]
    public async Task An_expired_card_is_declined()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 1);

        var res = await me.Place(25m, card: new { number = FakePaymentGateway.ApprovedCard, expMonth = 1, expYear = 2020, cvc = "123" });
        Assert.Equal(HttpStatusCode.PaymentRequired, res.StatusCode);
        Assert.Equal("Your card has expired.", await Title(res));
    }

    // ---- rule 7: idempotency ----

    [Fact]
    public async Task The_same_idempotency_key_returns_the_same_order_and_charges_once()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var key = Guid.NewGuid().ToString();

        var first = await me.PlaceOk(25m, key);
        var again = await me.Place(25m, key: key);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.Number, (await again.Content.ReadFromJsonAsync<OrderDto>(Json))!.Number);
        Assert.Equal((10, 1), await Stock(sku));
        Assert.Single(Gateway.Charges, c => c.IdempotencyKey.Contains(key));
    }

    [Fact]
    public async Task Two_identical_requests_at_once_make_one_order()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var key = Guid.NewGuid().ToString();

        var results = await Task.WhenAll(me.Place(25m, key: key), me.Place(25m, key: key));

        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Created);
        var numbers = await Task.WhenAll(results.Where(r => r.IsSuccessStatusCode).Select(async r => (await r.Content.ReadFromJsonAsync<OrderDto>(Json))!.Number));
        Assert.Single(numbers.Distinct());
        Assert.Equal(1, (await me.Get<PagedResult<OrderSummaryDto>>("/api/orders")).TotalCount);
        Assert.Equal((10, 1), await Stock(sku));
    }

    [Fact]
    public async Task An_order_needs_an_idempotency_key()
    {
        var me = await NewCustomer();
        var res = await me.Send(HttpMethod.Post, "/api/orders", new { address = Address(), payment = Card(), expectedTotal = 25m });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains(OrderService.IdempotencyHeader, problem!.Errors.Keys);
    }

    [Fact]
    public async Task The_address_and_card_are_validated()
    {
        var me = await NewCustomer();
        var res = await me.Send(HttpMethod.Post, "/api/orders",
            new { address = Address(fullName: " "), payment = new { number = "abc", expMonth = 13, expYear = 2030, cvc = "1" }, expectedTotal = 25m }, "k");

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Superset(new HashSet<string> { "Address.FullName", "Payment.Number", "Payment.ExpMonth", "Payment.Cvc" }, problem!.Errors.Keys.ToHashSet());
    }

    // ---- rule 5: racing for the last unit ----

    [Fact]
    public async Task Two_shoppers_racing_for_the_last_unit_one_wins()
    {
        var sku = await Stocked(1);
        var (ana, ben) = (await NewCustomer(), await NewCustomer());
        await ana.Add(sku, 1);
        await ben.Add(sku, 1);

        var results = await Task.WhenAll(ana.Place(25m), ben.Place(25m));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        Assert.Equal((1, 1), await Stock(sku));
    }

    // ---- rule 8: snapshots ----

    [Fact]
    public async Task An_order_keeps_what_was_bought_after_the_catalog_changes()
    {
        var sku = await Stocked(10, price: 20m);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var order = await me.PlaceOk(25m);

        await Change(sku, v => { v.Price = 99m; v.Name = "Renamed"; v.Product.Name = "Renamed product"; });

        var line = Assert.Single((await me.Get<OrderDto>($"/api/orders/{order.Number}")).Lines);
        Assert.Equal(("Order test " + sku, "One size", 20m), (line.ProductName, line.VariantName, line.UnitPrice));
    }

    // ---- rule 11: only your own orders ----

    [Fact]
    public async Task Customers_see_only_their_own_orders_newest_first()
    {
        var sku = await Stocked(10);
        var (ana, ben) = (await NewCustomer(), await NewCustomer());
        await ana.Add(sku, 1);
        var older = await ana.PlaceOk(25m);
        await ana.Add(sku, 2);
        var newer = await ana.PlaceOk(45m);

        var list = await ana.Get<PagedResult<OrderSummaryDto>>("/api/orders");
        Assert.Equal([(newer.Number, 2, 45m), (older.Number, 1, 25m)], list.Items.Select(o => (o.Number, o.ItemCount, o.Total)));

        Assert.Equal(0, (await ben.Get<PagedResult<OrderSummaryDto>>("/api/orders")).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Send(HttpMethod.Get, $"/api/orders/{older.Number}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Send(HttpMethod.Post, $"/api/orders/{older.Number}/cancel")).StatusCode);
    }

    // ---- rules 12, 13: cancelling ----

    [Fact]
    public async Task Cancelling_releases_the_stock_refunds_and_records_it()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 3);
        var order = await me.PlaceOk(65m);
        Assert.Equal((10, 3), await Stock(sku));

        var res = await me.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var cancelled = (await res.Content.ReadFromJsonAsync<OrderDto>(Json))!;

        Assert.Equal((OrderStatus.Cancelled, false), (cancelled.Status, cancelled.CanCancel));
        Assert.Equal([OrderStatus.Paid, OrderStatus.Cancelled], cancelled.Events.Select(e => e.Status));
        Assert.Equal((10, 0), await Stock(sku));
        Assert.Single(Gateway.Charges, c => c.Amount == 65m && Gateway.WasRefunded(c.Id));
    }

    [Fact]
    public async Task A_cancelled_order_cant_be_cancelled_again()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var order = await me.PlaceOk(25m);
        await me.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel");

        var res = await me.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal($"Order {order.Number} is cancelled and can't be cancelled.", await Title(res));
        Assert.Equal((10, 0), await Stock(sku)); // not released twice
    }
}
