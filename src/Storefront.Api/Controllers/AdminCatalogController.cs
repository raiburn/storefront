using Storefront.Api.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Catalog;
using Storefront.Api.Data;

namespace Storefront.Api.Controllers;

/// <summary>Products and their variants, for the store. Ids in the URL, not slugs: the slug itself can be edited.</summary>
[ApiController]
[Route("api/admin/products")]
[EvictsCatalogCache]
[Authorize(Roles = AppRoles.Admin)]
public class AdminProductsController(AdminCatalogService catalog) : ControllerBase
{
    /// <summary>
    /// Not named `q`: the URL has a `q` key, so model binding would take "q" as a prefix and look for q.Q, q.Page…,
    /// find nothing, and ignore the search without an error.
    /// </summary>
    [HttpGet]
    public Task<PagedResult<AdminProductSummaryDto>> List([FromQuery] AdminProductQuery query, CancellationToken ct) => catalog.ListAsync(query, ct);

    /// <summary>{id:int}: a route constraint, so /api/admin/products/abc is a 404 instead of a binding error.</summary>
    [HttpGet("{id:int}")]
    public Task<AdminProductDto> Get(int id, CancellationToken ct) => catalog.GetAsync(id, ct);

    /// <summary>POST creates (the server picks the id); 201 with a Location header pointing at the new product.</summary>
    [HttpPost]
    public async Task<ActionResult<AdminProductDto>> Create(CreateProductRequest req, CancellationToken ct)
    {
        var product = await catalog.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = product.Id }, product);
    }

    /// <summary>PUT replaces the product's editable fields as a whole, at a URL the client already knows.</summary>
    [HttpPut("{id:int}")]
    public Task<AdminProductDto> Update(int id, UpdateProductRequest req, CancellationToken ct) => catalog.UpdateAsync(id, req, ct);

    /// <summary>Returns the whole product, so the editor can refresh its variant list from one response.</summary>
    [HttpPost("{id:int}/variants")]
    public async Task<ActionResult<AdminProductDto>> AddVariant(int id, CreateVariantRequest req, CancellationToken ct)
    {
        var product = await catalog.AddVariantAsync(id, req, ct);
        return CreatedAtAction(nameof(Get), new { id }, product);
    }

    [HttpPut("{id:int}/variants/{variantId:int}")]
    public Task<AdminProductDto> UpdateVariant(int id, int variantId, UpdateVariantRequest req, CancellationToken ct) =>
        catalog.UpdateVariantAsync(id, variantId, req, ct);
}

[ApiController]
[Route("api/admin/categories")]
[EvictsCatalogCache]
[Authorize(Roles = AppRoles.Admin)]
public class AdminCategoriesController(AdminCatalogService catalog) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<AdminCategoryDto>> List(CancellationToken ct) => catalog.ListCategoriesAsync(ct);

    [HttpPost]
    public async Task<ActionResult<AdminCategoryDto>> Create(CategoryRequest req, CancellationToken ct)
    {
        var category = await catalog.CreateCategoryAsync(req, ct);
        return Created($"/api/admin/categories/{category.Id}", category);
    }

    [HttpPut("{id:int}")]
    public Task<AdminCategoryDto> Update(int id, CategoryRequest req, CancellationToken ct) => catalog.UpdateCategoryAsync(id, req, ct);

    /// <summary>204 No Content: done, nothing to send back. 409 while it has products.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await catalog.DeleteCategoryAsync(id, ct);
        return NoContent();
    }
}
