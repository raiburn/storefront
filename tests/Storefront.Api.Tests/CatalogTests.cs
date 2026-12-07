using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Storefront.Api.Catalog;

namespace Storefront.Api.Tests;

public class CatalogTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _client = api.CreateClient();

    private async Task<PagedResult<ProductSummaryDto>> Search(string query = "")
    {
        var result = await _client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>($"/api/products{query}", Json);
        return result!;
    }

    [Fact]
    public async Task Health_check_answers()
    {
        var res = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Categories_count_only_active_products()
    {
        var categories = (await _client.GetFromJsonAsync<List<CategoryDto>>("/api/categories", Json))!;
        Assert.Equal(["Bags", "Outerwear", "Shirts"], categories.Select(c => c.Name));
        // the discontinued vest is hidden
        Assert.Equal(2, categories.Single(c => c.Slug == "outerwear").ProductCount);
    }

    [Fact]
    public async Task Lists_active_products_newest_first()
    {
        var result = await Search();
        Assert.Equal(4, result.TotalCount);
        Assert.DoesNotContain(result.Items, p => p.Slug == "discontinued-vest");
        Assert.Equal("waxed-canvas-tote", result.Items[0].Slug);
    }

    [Fact]
    public async Task Summaries_show_the_price_range_and_stock()
    {
        var jacket = (await Search("?search=jacket")).Items.Single();
        Assert.Equal(129.00m, jacket.MinPrice);
        Assert.Equal(129.00m, jacket.MaxPrice);
        Assert.True(jacket.InStock);
    }

    [Theory]
    [InlineData("?search=canvas", new[] { "waxed-canvas-tote", "canvas-work-jacket" })]
    [InlineData("?search=pocket", new[] { "packable-rain-shell", "canvas-work-jacket" })] // matches the description
    [InlineData("?category=shirts", new[] { "flannel-shirt" })]
    [InlineData("?maxPrice=60", new[] { "flannel-shirt" })]
    [InlineData("?minPrice=60&maxPrice=100", new[] { "waxed-canvas-tote", "packable-rain-shell" })]
    [InlineData("?category=outerwear&search=rain", new[] { "packable-rain-shell" })]
    [InlineData("?search=nothing-like-this", new string[0])]
    public async Task Filters(string query, string[] expected)
    {
        var result = await Search(query);
        Assert.Equal(expected, result.Items.Select(p => p.Slug));
    }

    [Theory]
    [InlineData("priceAsc", new[] { "flannel-shirt", "waxed-canvas-tote", "packable-rain-shell", "canvas-work-jacket" })]
    [InlineData("priceDesc", new[] { "canvas-work-jacket", "packable-rain-shell", "waxed-canvas-tote", "flannel-shirt" })]
    [InlineData("name", new[] { "canvas-work-jacket", "flannel-shirt", "packable-rain-shell", "waxed-canvas-tote" })]
    public async Task Sorts(string sort, string[] expected)
    {
        var result = await Search($"?sort={sort}");
        Assert.Equal(expected, result.Items.Select(p => p.Slug));
    }

    [Fact]
    public async Task Pages_through_results()
    {
        var page2 = await Search("?sort=name&pageSize=3&page=2");
        Assert.Equal(4, page2.TotalCount);
        Assert.Equal(2, page2.TotalPages);
        Assert.Equal(["waxed-canvas-tote"], page2.Items.Select(p => p.Slug));
    }

    [Fact]
    public async Task Caps_the_page_size()
    {
        var result = await Search("?pageSize=5000");
        Assert.Equal(CatalogService.MaxPageSize, result.PageSize);
    }

    [Fact]
    public async Task Rejects_a_min_price_above_the_max()
    {
        var res = await _client.GetAsync("/api/products?minPrice=100&maxPrice=10");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("minPrice", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Product_page_lists_variants_cheapest_first()
    {
        var shirt = await _client.GetFromJsonAsync<ProductDetailDto>("/api/products/flannel-shirt", Json);
        Assert.Equal("Shirts", shirt!.Category.Name);
        Assert.Equal(["SHT-FLN-M-RED", "SHT-FLN-L-GRN"], shirt.Variants.Select(v => v.Sku));
        Assert.Equal(4, shirt.Variants[1].Stock);
    }

    [Theory]
    [InlineData("/api/products/no-such-product")]
    [InlineData("/api/products/discontinued-vest")]
    public async Task Missing_or_inactive_product_is_404(string url)
    {
        var res = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
