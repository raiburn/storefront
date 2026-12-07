using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Catalog;

namespace Storefront.Api.Controllers;

[ApiController]
[Route("api")]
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
