using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>
/// Output caching on the catalog. The shared factory turns it off (other tests edit the catalog straight in the
/// database), so each test here starts its own host with the 60-second cache on. "Changed straight in the database"
/// is how these tests tell a cached answer from a fresh one: only an admin edit through the API evicts the cache.
/// </summary>
[Collection("api")]
public class CachingTests(ApiFactory api) : OrderTestBase(api), IDisposable
{
    private readonly WebApplicationFactory<Program> _cached = api.WithWebHostBuilder(b => b.UseSetting("Caching:CatalogSeconds", "60"));

    public void Dispose() => _cached.Dispose();

    private HttpClient Client() => _cached.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });

    [Fact]
    public async Task A_product_page_is_served_from_the_cache_after_the_first_request()
    {
        var slug = (await Stocked(5)).ToLowerInvariant();
        var client = Client();
        var first = await client.GetFromJsonAsync<ProductDetailDto>($"/api/products/{slug}");

        await Rename(slug, "Renamed in the database");

        var second = await client.GetFromJsonAsync<ProductDetailDto>($"/api/products/{slug}");
        Assert.Equal(first!.Name, second!.Name); // the cached copy, not the database
    }

    [Fact]
    public async Task Signed_in_shoppers_get_the_cached_copy_too()
    {
        var slug = (await Stocked(5)).ToLowerInvariant();
        var anonymous = Client();
        var first = await anonymous.GetFromJsonAsync<ProductDetailDto>($"/api/products/{slug}");
        await Rename(slug, "Renamed for the signed-in test");

        var signedIn = Client();
        signedIn.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await CustomerToken());
        var second = await signedIn.GetFromJsonAsync<ProductDetailDto>($"/api/products/{slug}");

        Assert.Equal(first!.Name, second!.Name);
    }

    [Fact]
    public async Task Each_query_string_is_cached_separately()
    {
        var sku = await Stocked(5);
        var client = Client();
        var before = await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>($"/api/products?search={sku}");
        Assert.Single(before!.Items);

        await Rename(sku.ToLowerInvariant(), "Renamed " + sku);

        // the same query: still the cached page
        var same = await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>($"/api/products?search={sku}");
        Assert.Equal(before.Items[0].Name, same!.Items[0].Name);
        // a different query is a different cache entry, so it reads the database
        var other = await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>($"/api/products?search={sku}&pageSize=5");
        Assert.Equal("Renamed " + sku, other!.Items[0].Name);
    }

    [Fact]
    public async Task An_admin_edit_evicts_the_cache_at_once()
    {
        var client = Client();
        var before = await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories");
        var admin = Client();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await AdminToken());
        var name = "Cache test " + Guid.NewGuid().ToString("N")[..8];

        var created = await admin.PostAsJsonAsync("/api/admin/categories", new { name });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<CategoryDto>(Json))!.Id;
        try
        {
            var after = await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories");
            Assert.Equal(before!.Count + 1, after!.Count);
            Assert.Contains(after, c => c.Name == name);
        }
        finally
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/categories/{id}")).StatusCode);
        }
        Assert.DoesNotContain(await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories") ?? [], c => c.Name == name);
    }

    [Fact]
    public async Task A_404_isnt_cached_so_a_new_product_shows_at_once()
    {
        var client = Client();
        var slug = "not-yet-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/products/{slug}")).StatusCode);

        var sku = await Stocked(5);
        await Db(async db =>
        {
            await db.Products.Where(p => p.Slug == sku.ToLowerInvariant()).ExecuteUpdateAsync(s => s.SetProperty(p => p.Slug, slug));
        });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/products/{slug}")).StatusCode);
    }

    [Fact]
    public async Task The_cart_is_never_cached()
    {
        var me = (await NewCustomer()).On(Client());
        var sku = await Stocked(5);
        var empty = await me.Get<CartView>("/api/cart");
        Assert.Empty(empty.Items);

        await me.Add(sku, 1);

        Assert.Single((await me.Get<CartView>("/api/cart")).Items);
    }

    // ---- helpers ----

    private sealed record CartView(List<object> Items);

    private Task Rename(string slug, string name) =>
        Db(db => db.Products.Where(p => p.Slug == slug).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, name)));

    private async Task Db(Func<StoreDbContext, Task> body)
    {
        using var scope = Api.Services.CreateScope();
        await body(scope.ServiceProvider.GetRequiredService<StoreDbContext>());
    }

    private async Task<string> CustomerToken()
    {
        var email = $"cache-{Guid.NewGuid():N}@example.com";
        await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "correct-horse", displayName = "Cache" });
        return await Login(email, "correct-horse");
    }

    private Task<string> AdminToken() => Login(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

    private async Task<string> Login(string email, string password)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email, password });
        return (await res.Content.ReadFromJsonAsync<AuthResponse>())!.AccessToken;
    }
}
