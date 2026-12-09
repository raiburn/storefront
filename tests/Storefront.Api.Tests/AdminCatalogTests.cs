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
using Storefront.Api.Catalog;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>
/// Admin products, variants and categories, one or more tests per spec rule. Products are made in the seed categories
/// and deactivated afterwards; categories made here are deleted, so the catalog tests' exact lists still hold.
/// </summary>
[Collection("api")]
public class AdminCatalogTests(ApiFactory api) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _admin = api.Client();
    private readonly List<int> _products = [];
    private int _bags;

    public async Task InitializeAsync()
    {
        var res = await _admin.PostAsJsonAsync("/api/auth/login", new { email = ApiFactory.AdminEmail, password = ApiFactory.AdminPassword });
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        _admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        _bags = (await Db(db => db.Categories.SingleAsync(c => c.Slug == "bags"))).Id;
    }

    public async Task DisposeAsync() =>
        await Db(db => db.Products.Where(p => _products.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false)));

    // ---- helpers ----

    private async Task<T> Db<T>(Func<StoreDbContext, Task<T>> body)
    {
        using var scope = api.Services.CreateScope();
        return await body(scope.ServiceProvider.GetRequiredService<StoreDbContext>());
    }

    /// <summary>A signed-in customer (a bearer token, so their cart needs no cookie).</summary>
    private async Task<HttpClient> Shopper()
    {
        var client = api.Client();
        var reg = await client.PostAsJsonAsync("/api/auth/register", new { email = $"cat-{Tag()}@example.com", password = "correct-horse", displayName = "Shopper" });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await reg.Content.ReadFromJsonAsync<AuthResponse>())!.AccessToken);
        return client;
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(expected == res.StatusCode, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task<string?> Title(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<ProblemDetails>())?.Title;

    /// <summary>A new (inactive) product in Bags. Returns it as the admin sees it.</summary>
    private async Task<AdminProductDto> NewProduct(string? name = null, string? slug = null)
    {
        var res = await _admin.PostAsJsonAsync("/api/admin/products", new { name = name ?? "Admin test " + Tag(), slug, description = "Made by a test", categoryId = _bags });
        var product = await Read<AdminProductDto>(res, HttpStatusCode.Created);
        _products.Add(product.Id);
        return product;
    }

    private async Task<AdminProductDto> AddVariant(AdminProductDto p, string? sku = null, decimal price = 25m, string name = "One size") =>
        await Read<AdminProductDto>(await _admin.PostAsJsonAsync($"/api/admin/products/{p.Id}/variants", new { sku = sku ?? "ADM-" + Tag().ToUpperInvariant(), name, price }), HttpStatusCode.Created);

    private static object Edit(AdminProductDto p, bool? isActive = null, string? name = null, string? slug = null, string? version = null) => new
    {
        name = name ?? p.Name, slug = slug ?? p.Slug, description = p.Description, categoryId = p.CategoryId, imageUrl = p.ImageUrl,
        isActive = isActive ?? p.IsActive, version = version ?? p.Version,
    };

    private static object EditVariant(AdminVariantDto v, string? sku = null, decimal? price = null, bool? isActive = null, string? version = null) => new
    {
        sku = sku ?? v.Sku, name = v.Name, price = price ?? v.Price, isActive = isActive ?? v.IsActive, version = version ?? v.Version,
    };

    /// <summary>An active product with one active variant and this much stock in MAIN (through a receipt, so the SKU is in use).</summary>
    private async Task<(AdminProductDto Product, AdminVariantDto Variant)> OnSale(int stock = 5)
    {
        var p = await AddVariant(await NewProduct());
        var v = p.Variants[0];
        if (stock > 0)
        {
            var receipt = await _admin.PostAsJsonAsync("/api/inventory/movements", new { warehouse = "MAIN", sku = v.Sku, type = "receipt", quantity = stock, reason = "Admin catalog test" });
            Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);
        }
        p = await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}", Edit(p, isActive: true)));
        return (p, p.Variants[0]);
    }

    // ---- rule 1: admins only ----

    [Fact]
    public async Task The_admin_catalog_needs_the_admin_role()
    {
        var anonymous = api.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/categories")).StatusCode);

        var customer = await Shopper();
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/admin/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync("/api/admin/products", new { name = "x", categoryId = _bags })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync("/api/admin/categories", new { name = "x" })).StatusCode);
    }

    // ---- rule 2: the list ----

    [Fact]
    public async Task The_list_shows_inactive_products_and_ones_without_variants_and_filters()
    {
        var tag = Tag();
        var bare = await NewProduct("List bare " + tag);                // inactive, no variants
        var withVariant = await AddVariant(await NewProduct("List sold " + tag), sku: $"LST-{tag}".ToUpperInvariant(), price: 30m);

        var all = await Read<PagedResult<AdminProductSummaryDto>>(await _admin.GetAsync($"/api/admin/products?q={tag}"));
        Assert.Equal([withVariant.Id, bare.Id], all.Items.Select(p => p.Id)); // newest first
        var row = all.Items[0];
        Assert.Equal(("Bags", false, 1, 30m, 30m, 0), (row.Category, row.IsActive, row.VariantCount, row.MinPrice, row.MaxPrice, row.Available));
        Assert.Null(all.Items[1].MinPrice);

        // by a variant's SKU, in other case
        var bySku = await Read<PagedResult<AdminProductSummaryDto>>(await _admin.GetAsync($"/api/admin/products?q=lst-{tag}"));
        Assert.Equal([withVariant.Id], bySku.Items.Select(p => p.Id));

        var inactiveBags = await Read<PagedResult<AdminProductSummaryDto>>(await _admin.GetAsync($"/api/admin/products?q={tag}&status=inactive&categoryId={_bags}"));
        Assert.Equal(2, inactiveBags.TotalCount);
        var active = await Read<PagedResult<AdminProductSummaryDto>>(await _admin.GetAsync($"/api/admin/products?q={tag}&status=active"));
        Assert.Empty(active.Items);
    }

    // ---- rules 3 and 4: creating a product ----

    [Fact]
    public async Task A_new_product_gets_a_slug_from_its_name_and_starts_inactive()
    {
        var tag = Tag();
        var res = await _admin.PostAsJsonAsync("/api/admin/products", new { name = $"Camisa Añil  Ñandú {tag}!", description = "", categoryId = _bags });
        var p = await Read<AdminProductDto>(res, HttpStatusCode.Created);
        _products.Add(p.Id);

        Assert.Equal($"camisa-anil-nandu-{tag}", p.Slug); // accents stripped, spaces and symbols become one dash
        Assert.False(p.IsActive);
        Assert.Empty(p.Variants);
        Assert.Equal($"/api/admin/products/{p.Id}", res.Headers.Location!.AbsolutePath);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Client().GetAsync($"/api/products/{p.Slug}")).StatusCode); // not in the shop
    }

    [Fact]
    public async Task A_slug_must_be_well_formed_and_unique()
    {
        var first = await NewProduct();
        var taken = await _admin.PostAsJsonAsync("/api/admin/products", new { name = "Another", slug = first.Slug, categoryId = _bags });
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Contains("slug", await Title(taken));

        var bad = await _admin.PostAsJsonAsync("/api/admin/products", new { name = "Another", slug = "Not A Slug", categoryId = _bags });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Slug", (await bad.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);

        var noCategory = await _admin.PostAsJsonAsync("/api/admin/products", new { name = "Another", categoryId = 999999 });
        Assert.Equal(HttpStatusCode.BadRequest, noCategory.StatusCode);
    }

    [Fact]
    public async Task A_product_can_be_activated_only_with_an_active_variant()
    {
        var p = await NewProduct();
        var res = await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}", Edit(p, isActive: true));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("variant", await Title(res));

        p = await AddVariant(p);
        p = await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}", Edit(p, isActive: true)));
        Assert.True(p.IsActive);
        Assert.NotNull(p.UpdatedAt);
        Assert.Equal(HttpStatusCode.OK, (await api.Client().GetAsync($"/api/products/{p.Slug}")).StatusCode); // now in the shop
    }

    // ---- rule 5: variants ----

    [Fact]
    public async Task A_variant_needs_a_unique_well_formed_sku_and_a_price()
    {
        var p = await NewProduct();
        var sku = "ADM-" + Tag().ToUpperInvariant();
        p = await AddVariant(p, sku: sku.ToLowerInvariant(), price: 19.99m); // typed in lowercase: stored in uppercase
        Assert.Equal(sku, p.Variants.Single().Sku);
        Assert.Equal(19.99m, p.Variants.Single().Price);

        var other = await NewProduct();
        var url = $"/api/admin/products/{other.Id}/variants";
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync(url, new { sku, name = "Dup", price = 1m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync(url, new { sku = "HAS SPACE", name = "x", price = 1m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync(url, new { sku = "OK-1", name = "x", price = -1m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync(url, new { sku = "OK-1", name = "x", price = 1.234m })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PostAsJsonAsync("/api/admin/products/999999/variants", new { sku = "OK-1", name = "x", price = 1m })).StatusCode);
    }

    // ---- rule 6: SKU locked once used ----

    [Fact]
    public async Task A_sku_can_be_fixed_until_it_has_stock_movements_or_orders()
    {
        var p = await AddVariant(await NewProduct());
        var v = p.Variants[0];
        Assert.False(v.SkuLocked);
        var fixedSku = "FIX-" + Tag().ToUpperInvariant();
        p = await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, sku: fixedSku)));
        v = p.Variants[0];
        Assert.Equal(fixedSku, v.Sku);

        var receipt = await _admin.PostAsJsonAsync("/api/inventory/movements", new { warehouse = "MAIN", sku = v.Sku, type = "receipt", quantity = 3, reason = "Test" });
        Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);
        v = (await Read<AdminProductDto>(await _admin.GetAsync($"/api/admin/products/{p.Id}"))).Variants[0];
        Assert.True(v.SkuLocked);
        Assert.Equal(3, v.Available);

        var res = await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, sku: "NEW-" + Tag().ToUpperInvariant()));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains(v.Sku, await Title(res));

        // the rest of the variant still edits
        var priced = await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, price: 31m)));
        Assert.Equal(31m, priced.Variants[0].Price);
    }

    // ---- rules 7 and 8: price changes and retiring a variant, seen from the shop and the cart ----

    [Fact]
    public async Task A_price_change_shows_in_carts_and_a_retired_variant_becomes_unavailable()
    {
        var (p, v) = await OnSale(stock: 5);
        var keep = (await AddVariant(p, price: 40m)).Variants.Single(x => x.Id != v.Id);
        var shopper = await Shopper();
        Assert.Equal(HttpStatusCode.OK, (await shopper.PostAsJsonAsync("/api/cart/items", new { sku = v.Sku, quantity = 1 })).StatusCode);

        var repriced = await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, price: 30m)));
        var cart = (await shopper.GetFromJsonAsync<CartDto>("/api/cart", Json))!;
        Assert.Equal((30m, (decimal?)25m), (cart.Items[0].UnitPrice, cart.Items[0].PreviousPrice));

        v = repriced.Variants.Single(x => x.Id == v.Id);
        await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, isActive: false)));

        cart = (await shopper.GetFromJsonAsync<CartDto>("/api/cart", Json))!;
        Assert.Equal(CartProblem.Unavailable, cart.Items[0].Problem);
        var detail = (await shopper.GetFromJsonAsync<ProductDetailDto>($"/api/products/{p.Slug}", Json))!;
        Assert.Equal([keep.Sku], detail.Variants.Select(x => x.Sku)); // the shop only shows the active one
        Assert.Equal(HttpStatusCode.NotFound, (await shopper.PostAsJsonAsync("/api/cart/items", new { sku = v.Sku, quantity = 1 })).StatusCode);
    }

    [Fact]
    public async Task Retiring_the_last_variant_takes_the_product_out_of_the_shop_but_keeps_it_for_the_admin()
    {
        var (p, v) = await OnSale();
        await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, isActive: false)));

        Assert.Equal(HttpStatusCode.NotFound, (await api.Client().GetAsync($"/api/products/{p.Slug}")).StatusCode);
        var shop = (await api.Client().GetFromJsonAsync<PagedResult<ProductSummaryDto>>($"/api/products?search={Uri.EscapeDataString(p.Name)}", Json))!;
        Assert.Empty(shop.Items);
        var admin = await Read<AdminProductDto>(await _admin.GetAsync($"/api/admin/products/{p.Id}"));
        Assert.False(admin.Variants.Single().IsActive);
    }

    // ---- rule 10: stale versions ----

    [Fact]
    public async Task A_save_based_on_an_old_version_is_refused()
    {
        var p = await NewProduct();
        var first = await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}", Edit(p, name: "Saved first " + Tag())));

        var stale = await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}", Edit(p, name: "From an old copy")); // p.Version is old
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("changed", await Title(stale));
        Assert.Equal(first.Name, (await Read<AdminProductDto>(await _admin.GetAsync($"/api/admin/products/{p.Id}"))).Name);

        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}", Edit(first, version: "not base64!"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PutAsJsonAsync("/api/admin/products/999999", Edit(first))).StatusCode);

        // variants have their own version
        var withVariant = await AddVariant(first);
        var v = withVariant.Variants[0];
        await Read<AdminProductDto>(await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, price: 11m)));
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PutAsJsonAsync($"/api/admin/products/{p.Id}/variants/{v.Id}", EditVariant(v, price: 12m))).StatusCode);
    }

    [Fact]
    public async Task A_variant_is_edited_only_through_its_own_product()
    {
        var a = await AddVariant(await NewProduct());
        var b = await NewProduct();
        var res = await _admin.PutAsJsonAsync($"/api/admin/products/{b.Id}/variants/{a.Variants[0].Id}", EditVariant(a.Variants[0], price: 1m));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    // ---- rule 11: categories ----

    [Fact]
    public async Task Categories_can_be_created_renamed_and_deleted_only_when_empty()
    {
        var tag = Tag();
        var created = await Read<AdminCategoryDto>(await _admin.PostAsJsonAsync("/api/admin/categories", new { name = $"Hats {tag}" }), HttpStatusCode.Created);
        try
        {
            Assert.Equal($"hats-{tag}", created.Slug);
            Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync("/api/admin/categories", new { name = "Dup", slug = created.Slug })).StatusCode);

            var renamed = await Read<AdminCategoryDto>(await _admin.PutAsJsonAsync($"/api/admin/categories/{created.Id}", new { name = $"Caps {tag}", slug = created.Slug }));
            Assert.Equal(($"Caps {tag}", created.Slug), (renamed.Name, renamed.Slug));

            var list = await Read<List<AdminCategoryDto>>(await _admin.GetAsync("/api/admin/categories"));
            Assert.Contains(list, c => c.Id == created.Id && c.ProductCount == 0);
            Assert.True(list.Single(c => c.Slug == "bags").ProductCount > 0);

            var busy = await _admin.DeleteAsync($"/api/admin/categories/{_bags}");
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Contains("product", await Title(busy));
        }
        finally
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"/api/admin/categories/{created.Id}")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.DeleteAsync($"/api/admin/categories/{created.Id}")).StatusCode);
    }

    // ---- rule 12: the database decides a race ----

    [Fact]
    public async Task Two_admins_taking_the_same_slug_at_once_get_one_201_and_one_409()
    {
        var slug = "race-" + Tag();
        var results = await Task.WhenAll(
            _admin.PostAsJsonAsync("/api/admin/products", new { name = "Race A", slug, categoryId = _bags }),
            _admin.PostAsJsonAsync("/api/admin/products", new { name = "Race B", slug, categoryId = _bags }));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        var winner = await results.Single(r => r.StatusCode == HttpStatusCode.Created).Content.ReadFromJsonAsync<AdminProductDto>(Json);
        _products.Add(winner!.Id);
    }
}
