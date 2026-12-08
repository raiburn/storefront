using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;
using Storefront.Api.Data;
using Storefront.Api.Inventory;

namespace Storefront.Api.Tests;

/// <summary>
/// The almacén endpoints, one test per spec rule. Each test makes its own almacenes and its own
/// hidden (inactive) product, so it never changes what the catalog tests or other tests see.
/// </summary>
[Collection("api")]
public class InventoryTests(ApiFactory api) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _client = api.Client();

    public async Task InitializeAsync()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email = ApiFactory.AdminEmail, password = ApiFactory.AdminPassword });
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- helpers ----

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}".ToUpperInvariant();

    /// <summary>An active almacén with a fresh code.</summary>
    private async Task<string> NewWarehouse()
    {
        var code = Unique("T");
        var res = await _client.PostAsJsonAsync("/api/warehouses", new { code, name = "Test " + code });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return code;
    }

    /// <summary>A variant on an inactive product: invisible to the storefront, fine for stock.</summary>
    private async Task<string> NewSku(bool productActive = false)
    {
        var sku = Unique("SKU");
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        var category = db.Categories.First();
        db.Products.Add(new Product
        {
            Name = "Inventory test " + sku, Slug = sku.ToLowerInvariant(), CategoryId = category.Id, IsActive = productActive,
            Variants = [new() { Sku = sku, Name = "One size", Price = 10m }],
        });
        await db.SaveChangesAsync();
        return sku;
    }

    private Task<HttpResponseMessage> Move(string warehouse, string sku, string type, int? quantity = null, int? counted = null, string reason = "test", string? reference = null) =>
        _client.PostAsJsonAsync("/api/inventory/movements", new { warehouse, sku, type, quantity, countedQuantity = counted, reason, reference });

    private async Task<MovementDto> MoveOk(string warehouse, string sku, string type, int? quantity = null, int? counted = null)
    {
        var res = await Move(warehouse, sku, type, quantity, counted);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<MovementDto>(Json))!;
    }

    private Task<HttpResponseMessage> Transfer(string from, string to, string sku, int quantity) =>
        _client.PostAsJsonAsync("/api/inventory/transfers", new { from, to, sku, quantity, reason = "rebalance" });

    private async Task<InventoryRowDto?> Level(string warehouse, string sku)
    {
        var page = await _client.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/inventory?warehouse={warehouse}&search={sku}", Json);
        return page!.Items.SingleOrDefault(r => r.Sku == sku);
    }

    private static async Task<string?> Title(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<ProblemDetails>())?.Title;

    // ---- access ----

    [Fact]
    public async Task Customers_and_anonymous_users_are_kept_out()
    {
        var anonymous = api.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/warehouses")).StatusCode);

        var reg = await anonymous.PostAsJsonAsync("/api/auth/register", new { email = $"c-{Guid.NewGuid():N}@example.com", password = "correct-horse", displayName = "C" });
        var customer = (await reg.Content.ReadFromJsonAsync<AuthResponse>())!;
        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", customer.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/inventory")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.PostAsJsonAsync("/api/inventory/movements", new { })).StatusCode);
    }

    // ---- rule 1: almacenes ----

    [Fact]
    public async Task Creates_an_almacen_and_lists_it()
    {
        var res = await _client.PostAsJsonAsync("/api/warehouses", new { code = " hmo-01x ", name = "  Hermosillo  " });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = (await res.Content.ReadFromJsonAsync<WarehouseDto>(Json))!;
        Assert.Equal(new WarehouseDto("HMO-01X", "Hermosillo", true, false, 0, 0), created);

        var all = await _client.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Json);
        Assert.Equal("MAIN", all![0].Code); // the shipping almacén comes first
        Assert.Contains(all, w => w.Code == "HMO-01X");
    }

    [Fact]
    public async Task Almacen_codes_can_not_be_reused()
    {
        var res = await _client.PostAsJsonAsync("/api/warehouses", new { code = "main", name = "Again" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("Almacén code MAIN is already used.", await Title(res));
    }

    [Theory]
    [InlineData("", "Name")]
    [InlineData("A", "Name")]
    [InlineData("has space", "Name")]
    [InlineData("OK-CODE", "")]
    public async Task Bad_almacen_input_is_a_400(string code, string name)
    {
        var res = await _client.PostAsJsonAsync("/api/warehouses", new { code, name });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Exactly_one_almacen_ships_online_orders()
    {
        var code = await NewWarehouse();

        // can't just switch it off
        var off = await _client.PatchAsJsonAsync("/api/warehouses/MAIN", new { isFulfillment = false });
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);

        // moving it clears the old one in the same transaction
        var moved = await _client.PatchAsJsonAsync($"/api/warehouses/{code}", new { isFulfillment = true });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var all = await _client.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Json);
        Assert.Equal([code], all!.Where(w => w.IsFulfillment).Select(w => w.Code));

        // the shipping almacén can't be deactivated
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PatchAsJsonAsync($"/api/warehouses/{code}", new { isActive = false })).StatusCode);

        // put it back for the other tests
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync("/api/warehouses/MAIN", new { isFulfillment = true })).StatusCode);
    }

    [Fact]
    public async Task Unknown_almacen_or_sku_is_a_404()
    {
        var sku = await NewSku();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PatchAsJsonAsync("/api/warehouses/NOPE-123", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Move("NOPE-123", sku, "receipt", 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Move("MAIN", "NO-SUCH-SKU", "receipt", 1)).StatusCode);
    }

    // ---- rules 2, 4, 5: movements ----

    [Fact]
    public async Task A_receipt_adds_units_and_writes_the_ledger_with_who_did_it()
    {
        var (w, sku) = (await NewWarehouse(), await NewSku());

        var res = await Move(w, sku, "receipt", 10, reference: "PO-881");
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var m = (await res.Content.ReadFromJsonAsync<MovementDto>(Json))!;
        Assert.Equal((MovementType.Receipt, 10, 10, "PO-881", "Admin"), (m.Type, m.Quantity, m.OnHandAfter, m.Reference, m.CreatedBy));

        var level = (await Level(w, sku))!;
        Assert.Equal((10, 0, 10), (level.OnHand, level.Reserved, level.Available));
    }

    [Fact]
    public async Task An_issue_removes_units_but_never_more_than_available()
    {
        var (w, sku) = (await NewWarehouse(), await NewSku());
        await MoveOk(w, sku, "receipt", 5);

        var m = await MoveOk(w, sku, "issue", 3);
        Assert.Equal((-3, 2), (m.Quantity, m.OnHandAfter));

        var tooMany = await Move(w, sku, "issue", 3);
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        Assert.Equal($"Only 2 of {sku} available in {w}.", await Title(tooMany));
        Assert.Equal(2, (await Level(w, sku))!.OnHand);
    }

    [Fact]
    public async Task An_adjustment_sets_the_counted_total_and_records_the_difference()
    {
        var (w, sku) = (await NewWarehouse(), await NewSku());
        await MoveOk(w, sku, "receipt", 10);

        var down = await MoveOk(w, sku, "adjustment", counted: 7);
        Assert.Equal((MovementType.Adjustment, -3, 7), (down.Type, down.Quantity, down.OnHandAfter));
        var up = await MoveOk(w, sku, "adjustment", counted: 9);
        Assert.Equal((2, 9), (up.Quantity, up.OnHandAfter));
    }

    [Theory]
    [InlineData("receipt", null, null)]   // no quantity
    [InlineData("receipt", 0, null)]      // zero
    [InlineData("issue", -2, null)]       // negative
    [InlineData("adjustment", 5, null)]   // quantity instead of the count
    [InlineData("transferIn", 5, null)]   // transfers have their own endpoint
    [InlineData("whatever", 5, null)]     // not a type
    public async Task Bad_movement_input_is_a_400(string type, int? quantity, int? counted)
    {
        var (w, sku) = (await NewWarehouse(), await NewSku());
        Assert.Equal(HttpStatusCode.BadRequest, (await Move(w, sku, type, quantity, counted)).StatusCode);
    }

    [Fact]
    public async Task The_ledger_lists_newest_first_and_filters()
    {
        var (w, sku) = (await NewWarehouse(), await NewSku());
        await MoveOk(w, sku, "receipt", 4);
        await MoveOk(w, sku, "issue", 1);

        var page = await _client.GetFromJsonAsync<PagedResult<MovementDto>>($"/api/inventory/movements?warehouse={w}&sku={sku}", Json);
        Assert.Equal([MovementType.Issue, MovementType.Receipt], page!.Items.Select(m => m.Type));
        Assert.Equal(2, page.TotalCount);
    }

    // ---- rule 6: transfers ----

    [Fact]
    public async Task A_transfer_moves_units_as_two_paired_movements()
    {
        var (a, b, sku) = (await NewWarehouse(), await NewWarehouse(), await NewSku());
        await MoveOk(a, sku, "receipt", 8);

        var res = await Transfer(a, b, sku, 5);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var t = (await res.Content.ReadFromJsonAsync<TransferDto>(Json))!;
        Assert.Equal((a, -5, 3), (t.Out.Warehouse, t.Out.Quantity, t.Out.OnHandAfter));
        Assert.Equal((b, 5, 5), (t.In.Warehouse, t.In.Quantity, t.In.OnHandAfter));
        Assert.Equal(t.TransferId, t.Out.TransferId);
        Assert.Equal(t.TransferId, t.In.TransferId);
        Assert.Equal(3, (await Level(a, sku))!.OnHand);
        Assert.Equal(5, (await Level(b, sku))!.OnHand);
    }

    [Fact]
    public async Task A_transfer_without_enough_stock_changes_nothing()
    {
        var (a, b, sku) = (await NewWarehouse(), await NewWarehouse(), await NewSku());
        await MoveOk(a, sku, "receipt", 2);

        Assert.Equal(HttpStatusCode.Conflict, (await Transfer(a, b, sku, 3)).StatusCode);
        Assert.Equal(2, (await Level(a, sku))!.OnHand);
        Assert.Null(await Level(b, sku));
    }

    [Fact]
    public async Task A_transfer_to_the_same_almacen_is_a_400()
    {
        var (a, sku) = (await NewWarehouse(), await NewSku());
        Assert.Equal(HttpStatusCode.BadRequest, (await Transfer(a, a.ToLowerInvariant(), sku, 1)).StatusCode);
    }

    // ---- rule 7: concurrency ----

    [Fact]
    public async Task Parallel_issues_never_oversell()
    {
        var (w, sku) = (await NewWarehouse(), await NewSku());
        await MoveOk(w, sku, "receipt", 10);

        // 10 requests at once each try to take 3; at most 3 can succeed
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Move(w, sku, "issue", 3)));
        var statuses = results.Select(r => r.StatusCode).ToList();

        Assert.All(statuses, s => Assert.Contains(s, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        var sold = statuses.Count(s => s == HttpStatusCode.Created);
        Assert.InRange(sold, 1, 3);
        Assert.Equal(10 - 3 * sold, (await Level(w, sku))!.OnHand);

        // and the ledger agrees with the number
        var ledger = await _client.GetFromJsonAsync<PagedResult<MovementDto>>($"/api/inventory/movements?warehouse={w}&sku={sku}", Json);
        Assert.Equal(10 - 3 * sold, ledger!.Items.Sum(m => m.Quantity));
    }

    // ---- rule 8: inactive almacenes ----

    [Fact]
    public async Task Inactive_almacenes_keep_history_but_take_no_movements()
    {
        var (a, b, sku) = (await NewWarehouse(), await NewWarehouse(), await NewSku());
        await MoveOk(a, sku, "receipt", 4);
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync($"/api/warehouses/{a}", new { isActive = false })).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await Move(a, sku, "receipt", 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Transfer(a, b, sku, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Transfer(b, a, sku, 1)).StatusCode);
        Assert.Equal(4, (await Level(a, sku))!.OnHand); // still listed, with its history
    }

    // ---- rule 9: the storefront counts active almacenes ----

    [Fact]
    public async Task Storefront_stock_is_available_units_across_active_almacenes()
    {
        var (a, b, sku) = (await NewWarehouse(), await NewWarehouse(), await NewSku(productActive: false));
        await MoveOk(a, sku, "receipt", 3);
        await MoveOk(b, sku, "receipt", 4);

        // the product is hidden from the catalog, so ask the service directly with a query the catalog uses
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        int StoreStock() => db.ProductVariants.Where(v => v.Sku == sku)
            .Select(v => v.Inventory.Where(i => i.Warehouse.IsActive).Sum(i => i.OnHand - i.Reserved)).Single();

        Assert.Equal(7, StoreStock());
        await _client.PatchAsJsonAsync($"/api/warehouses/{b}", new { isActive = false });
        Assert.Equal(3, StoreStock());
    }

    // ---- rule 10: low stock ----

    [Fact]
    public async Task Low_stock_filter_shows_rows_at_or_below_their_reorder_point()
    {
        var (w, low, fine) = (await NewWarehouse(), await NewSku(), await NewSku());
        await MoveOk(w, low, "receipt", 3);
        await MoveOk(w, fine, "receipt", 30);
        foreach (var sku in new[] { low, fine })
            Assert.Equal(HttpStatusCode.NoContent, (await _client.PutAsJsonAsync("/api/inventory/reorder-point", new { warehouse = w, sku, reorderPoint = 3 })).StatusCode);

        var page = await _client.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/inventory?warehouse={w}&lowStock=true", Json);
        var row = Assert.Single(page!.Items);
        Assert.Equal((low, true, 3), (row.Sku, row.IsLow, row.ReorderPoint));
    }
}
