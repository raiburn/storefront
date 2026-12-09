using Microsoft.EntityFrameworkCore;
using Storefront.Api.Data;

namespace Storefront.Api.Catalog;

public class CatalogService(StoreDbContext db)
{
    public const int MaxPageSize = 100;

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken ct) =>
        await db.Categories
            .OrderBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Slug, c.Products.Count(p => p.IsActive)))
            .ToListAsync(ct);

    public async Task<PagedResult<ProductSummaryDto>> SearchProductsAsync(ProductQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);

        // only active products with at least one active variant: something to sell
        var products = db.Products.Where(p => p.IsActive && p.Variants.Any(v => v.IsActive));

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim();
            products = products.Where(p => p.Name.Contains(term) || p.Description.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(q.Category))
            products = products.Where(p => p.Category.Slug == q.Category);
        // one variant has to fit the whole range, not one variant each end
        if (q.MinPrice is not null || q.MaxPrice is not null)
        {
            var min = q.MinPrice ?? 0;
            var max = q.MaxPrice ?? decimal.MaxValue;
            products = products.Where(p => p.Variants.Any(v => v.IsActive && v.Price >= min && v.Price <= max));
        }
        if (q.InStockOnly)
            products = products.Where(p => p.Variants.Any(v => v.IsActive && v.Inventory.Where(i => i.Warehouse.IsFulfillment).Sum(i => i.OnHand - i.Reserved) > 0));

        // sort on the entities; EF can't translate ordering by a property of a projected record
        products = q.Sort switch
        {
            ProductSort.PriceAsc => products.OrderBy(p => p.Variants.Where(v => v.IsActive).Min(v => v.Price)).ThenBy(p => p.Id),
            ProductSort.PriceDesc => products.OrderByDescending(p => p.Variants.Where(v => v.IsActive).Min(v => v.Price)).ThenBy(p => p.Id),
            ProductSort.Name => products.OrderBy(p => p.Name).ThenBy(p => p.Id),
            _ => products.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id),
        };

        var rows = products.Select(p => new ProductSummaryDto(
            p.Id,
            p.Name,
            p.Slug,
            p.Category.Slug,
            p.ImageUrl,
            p.Variants.Where(v => v.IsActive).Min(v => v.Price),
            p.Variants.Where(v => v.IsActive).Max(v => v.Price),
            p.Variants.Any(v => v.IsActive && v.Inventory.Where(i => i.Warehouse.IsFulfillment).Sum(i => i.OnHand - i.Reserved) > 0)));

        var total = await products.CountAsync(ct);
        var items = await rows.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ProductSummaryDto>(items, page, pageSize, total);
    }

    public async Task<ProductDetailDto?> GetProductAsync(string slug, CancellationToken ct) =>
        await db.Products
            .Where(p => p.Slug == slug && p.IsActive && p.Variants.Any(v => v.IsActive)) // same rule as the list
            .Select(p => new ProductDetailDto(
                p.Id,
                p.Name,
                p.Slug,
                p.Description,
                new CategoryDto(p.Category.Id, p.Category.Name, p.Category.Slug, 0),
                p.ImageUrl,
                p.Variants.Where(v => v.IsActive).OrderBy(v => v.Price).ThenBy(v => v.Id)
                    // stock shown = available units in the almacén that ships online orders (cart spec, decision 3)
                    .Select(v => new VariantDto(v.Id, v.Sku, v.Name, v.Price,
                        v.Inventory.Where(i => i.Warehouse.IsFulfillment).Sum(i => i.OnHand - i.Reserved)))
                    .ToList()))
            .FirstOrDefaultAsync(ct);
}
