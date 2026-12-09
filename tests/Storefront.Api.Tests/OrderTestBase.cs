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
/// What the order tests share: products they create themselves (active, with stock in MAIN and an opening-balance
/// movement, deactivated afterwards so the catalog tests never see them), customers, and placing orders.
/// </summary>
public abstract class OrderTestBase(ApiFactory api) : IAsyncLifetime
{
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    protected ApiFactory Api => api;
    protected readonly HttpClient _client = api.Client();
    private readonly List<int> _products = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        await db.Products.Where(p => _products.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
    }

    // ---- helpers ----

    protected FakePaymentGateway Gateway => (FakePaymentGateway)api.Services.GetRequiredService<IPaymentGateway>();

    /// <summary>A new active product with one variant and this many units in MAIN.</summary>
    protected async Task<string> Stocked(int onHand, decimal price = 20m)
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

    protected async Task<(int OnHand, int Reserved)> Stock(string sku)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        return await db.InventoryLevels.Where(l => l.Variant.Sku == sku && l.Warehouse.IsFulfillment)
            .Select(l => ValueTuple.Create(l.OnHand, l.Reserved)).SingleAsync();
    }

    protected async Task Change(string sku, Action<ProductVariant> change)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        change(await db.ProductVariants.Include(v => v.Product).Include(v => v.Inventory).SingleAsync(v => v.Sku == sku));
        await db.SaveChangesAsync();
    }

    protected static object Address(string fullName = "Ana López") =>
        new { fullName, line1 = "Calle Rosales 12", line2 = (string?)null, city = "Hermosillo", state = "Sonora", postalCode = "83000", country = "Mexico", phone = "+52 662 000 0000" };

/// <summary>How the page pays: a payment method id from Stripe.js (here one of Stripe's test ids).</summary>
    protected static object Pay(string paymentMethodId = FakePaymentGateway.Visa) => new { paymentMethodId };

    protected sealed class Customer(HttpClient client, string token)
    {
        /// <summary>The same signed-in customer, talking to another server (a factory with different settings).</summary>
        public Customer On(HttpClient other) => new(other, token);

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

        public Task<HttpResponseMessage> Place(decimal expectedTotal, object? payment = null, object? address = null, string? key = null) =>
            Send(HttpMethod.Post, "/api/orders", new { address = address ?? Address(), payment = payment ?? Pay(), expectedTotal }, key ?? Guid.NewGuid().ToString());

        public async Task<OrderDto> PlaceOk(decimal expectedTotal, string? key = null)
        {
            var res = await Place(expectedTotal, key: key);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            return (await res.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        }

        public async Task<T> Get<T>(string url) => (await (await Send(HttpMethod.Get, url)).Content.ReadFromJsonAsync<T>(Json))!;
    }

    protected async Task<Customer> NewCustomer()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email = $"order-{Guid.NewGuid():N}@example.com", password = "correct-horse", displayName = "Buyer" });
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        return new Customer(_client, auth.AccessToken);
    }

    protected static async Task<string?> Title(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<ProblemDetails>())?.Title;
}
