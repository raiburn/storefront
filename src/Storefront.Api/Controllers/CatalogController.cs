using Storefront.Api.Common;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Catalog;

namespace Storefront.Api.Controllers;

/// <summary>
/// The public catalog. Every action is output-cached under the "catalog" policy (Common/Caching.cs): 60 seconds,
/// for guests and signed-in shoppers alike, evicted as soon as an admin edits the catalog.
/// </summary>
[ApiController]
[Route("api")]
[OutputCache(PolicyName = CatalogCachePolicy.Name)]
public class CatalogController(CatalogService catalog) : ControllerBase
{
    [HttpGet("categories")]
    public Task<IReadOnlyList<CategoryDto>> Categories(CancellationToken ct) => catalog.GetCategoriesAsync(ct);

    /// <summary>Active products, filtered, sorted and paged.</summary>
    [HttpGet("products")]
    public async Task<ActionResult<PagedResult<ProductSummaryDto>>> Products([FromQuery] ProductQuery query, CancellationToken ct)
    {
        if (query.MinPrice is { } min && query.MaxPrice is { } max && min > max)
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["minPrice"] = ["minPrice can't be more than maxPrice."],
            }));
        return await catalog.SearchProductsAsync(query, ct);
    }

    [HttpGet("products/{slug}")]
    public async Task<ActionResult<ProductDetailDto>> Product(string slug, CancellationToken ct) =>
        await catalog.GetProductAsync(slug, ct) is { } product ? product : NotFound();
}
