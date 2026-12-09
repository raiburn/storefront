using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Storefront.Api.Common;
using Storefront.Api.Data;

namespace Storefront.Api.Catalog;

public class CatalogException(int status, string message, IDictionary<string, string[]>? errors = null)
    : AppException(status, message, errors)
{
    public static CatalogException Invalid(string field, string message) =>
        new(StatusCodes.Status400BadRequest, "One or more validation errors occurred.", new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>
/// The catalog as the store manages it: every product and variant, active or not. Nothing is deleted: products
/// and variants are retired with IsActive. Edits carry the row's version, so a stale one is a 409.
/// </summary>
public partial class AdminCatalogService(StoreDbContext db, TimeProvider clock)
{
    public const int MaxPageSize = 100;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlugChars();

    /// <summary>"Camisa Añil  Ñandú!" → "camisa-anil-nandu": accents off, anything else becomes one dash.</summary>
    public static string Slugify(string text, int maxLength = 200)
    {
        // FormD splits "ñ" into "n" + a combining tilde; dropping the combining marks leaves plain letters
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        var slug = NotSlugChars().Replace(plain.ToString().ToLowerInvariant(), "-").Trim('-');
        return slug.Length <= maxLength ? slug : slug[..maxLength].TrimEnd('-');
    }

    // ---------------- products ----------------

    public async Task<PagedResult<AdminProductSummaryDto>> ListAsync(AdminProductQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);

        IQueryable<Product> products = db.Products;
        if (q.CategoryId is { } categoryId) products = products.Where(p => p.CategoryId == categoryId);
        if (q.Status is { } status) products = products.Where(p => p.IsActive == (status == AdminProductStatus.Active));
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            var text = q.Q.Trim();
            products = products.Where(p => p.Name.Contains(text) || p.Slug.Contains(text) || p.Variants.Any(v => v.Sku.Contains(text)));
        }

        var items = await products
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new AdminProductSummaryDto(
                p.Id, p.Name, p.Slug, p.Category.Name, p.IsActive,
                p.Variants.Count,
                // (decimal?) so a product with nothing on sale gives null instead of failing on an empty MIN
                p.Variants.Where(v => v.IsActive).Min(v => (decimal?)v.Price),
                p.Variants.Where(v => v.IsActive).Max(v => (decimal?)v.Price),
                p.Variants.Where(v => v.IsActive).SelectMany(v => v.Inventory).Where(i => i.Warehouse.IsFulfillment).Sum(i => i.OnHand - i.Reserved),
                p.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<AdminProductSummaryDto>(items, page, pageSize, await products.CountAsync(ct));
    }

    public async Task<AdminProductDto> GetAsync(int id, CancellationToken ct)
    {
        // project the raw row first: EF can't turn Convert.ToBase64String into SQL, so the version is encoded after
        var row = await db.Products.Where(p => p.Id == id)
            .Select(p => new
            {
                p.Id, p.Name, p.Slug, p.Description, p.CategoryId, p.ImageUrl, p.IsActive, p.CreatedAt, p.UpdatedAt, p.RowVersion,
                Variants = p.Variants.OrderBy(v => v.Id).Select(v => new
                {
                    v.Id, v.Sku, v.Name, v.Price, v.IsActive, v.RowVersion,
                    Available = v.Inventory.Where(i => i.Warehouse.IsFulfillment).Sum(i => i.OnHand - i.Reserved),
                    // each Any() becomes an EXISTS subquery: no rows are loaded to answer "is it used?"
                    Locked = db.StockMovements.Any(m => m.VariantId == v.Id) || db.OrderLines.Any(l => l.VariantId == v.Id),
                }).ToList(),
            })
            .SingleOrDefaultAsync(ct) ?? throw NotFound("product", id);

        return new AdminProductDto(
            row.Id, row.Name, row.Slug, row.Description, row.CategoryId, row.ImageUrl, row.IsActive, row.CreatedAt, row.UpdatedAt,
            row.Variants.Select(v => new AdminVariantDto(v.Id, v.Sku, v.Name, v.Price, v.IsActive, v.Available, v.Locked, Version(v.RowVersion))).ToList(),
            Version(row.RowVersion));
    }

    /// <summary>A new product starts inactive, so it can't reach the shop half-made.</summary>
    public async Task<AdminProductDto> CreateAsync(CreateProductRequest req, CancellationToken ct)
    {
        await EnsureCategoryAsync(req.CategoryId, ct);
        var product = new Product
        {
            Name = req.Name.Trim(),
            Slug = SlugOrFromName(req.Slug, req.Name, "slug"),
            Description = req.Description?.Trim() ?? "",
            CategoryId = req.CategoryId,
            ImageUrl = Blank(req.ImageUrl),
            IsActive = false,
            CreatedAt = Now,
        };
        db.Products.Add(product);
        await SaveAsync(ct);
        return await GetAsync(product.Id, ct);
    }

    public async Task<AdminProductDto> UpdateAsync(int id, UpdateProductRequest req, CancellationToken ct)
    {
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw NotFound("product", id);
        ExpectVersion(product, req.Version);
        await EnsureCategoryAsync(req.CategoryId, ct);
        if (req.IsActive && !await db.ProductVariants.AnyAsync(v => v.ProductId == id && v.IsActive, ct))
            throw Conflict("Add an active variant before activating the product: the shop would show something nobody can buy.");

        product.Name = req.Name.Trim();
        product.Slug = SlugOrFromName(req.Slug, req.Name, "slug");
        product.Description = req.Description?.Trim() ?? "";
        product.CategoryId = req.CategoryId;
        product.ImageUrl = Blank(req.ImageUrl);
        product.IsActive = req.IsActive;
        product.UpdatedAt = Now;
        await SaveAsync(ct);
        return await GetAsync(id, ct);
    }

    // ---------------- variants ----------------

    public async Task<AdminProductDto> AddVariantAsync(int productId, CreateVariantRequest req, CancellationToken ct)
    {
        if (!await db.Products.AnyAsync(p => p.Id == productId, ct)) throw NotFound("product", productId);
        db.ProductVariants.Add(new ProductVariant
        {
            ProductId = productId,
            Sku = NormalizeSku(req.Sku),
            Name = req.Name.Trim(),
            Price = Cents(req.Price),
            CreatedAt = Now,
        });
        await SaveAsync(ct);
        return await GetAsync(productId, ct);
    }

    public async Task<AdminProductDto> UpdateVariantAsync(int productId, int variantId, UpdateVariantRequest req, CancellationToken ct)
    {
        // the product id in the URL must own the variant: /products/1/variants/{someone else's} is a 404
        var variant = await db.ProductVariants.SingleOrDefaultAsync(v => v.Id == variantId && v.ProductId == productId, ct)
            ?? throw NotFound("variant", variantId);
        ExpectVersion(variant, req.Version);

        var sku = NormalizeSku(req.Sku);
        if (sku != variant.Sku
            && (await db.StockMovements.AnyAsync(m => m.VariantId == variantId, ct) || await db.OrderLines.AnyAsync(l => l.VariantId == variantId, ct)))
            throw Conflict($"{variant.Sku} has stock movements or orders, so its SKU can't change. Retire it and add a new variant instead.");

        variant.Sku = sku;
        variant.Name = req.Name.Trim();
        variant.Price = Cents(req.Price);
        variant.IsActive = req.IsActive;
        await SaveAsync(ct);
        return await GetAsync(productId, ct);
    }

    // ---------------- categories ----------------

    public async Task<IReadOnlyList<AdminCategoryDto>> ListCategoriesAsync(CancellationToken ct) =>
        await db.Categories.OrderBy(c => c.Name)
            .Select(c => new AdminCategoryDto(c.Id, c.Name, c.Slug, c.Products.Count))
            .ToListAsync(ct);

    public async Task<AdminCategoryDto> CreateCategoryAsync(CategoryRequest req, CancellationToken ct)
    {
        var category = new Category { Name = req.Name.Trim(), Slug = SlugOrFromName(req.Slug, req.Name, "slug", maxLength: 100) };
        db.Categories.Add(category);
        await SaveAsync(ct);
        return new AdminCategoryDto(category.Id, category.Name, category.Slug, 0);
    }

    public async Task<AdminCategoryDto> UpdateCategoryAsync(int id, CategoryRequest req, CancellationToken ct)
    {
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound("category", id);
        category.Name = req.Name.Trim();
        category.Slug = SlugOrFromName(req.Slug, req.Name, "slug", maxLength: 100);
        await SaveAsync(ct);
        return new AdminCategoryDto(category.Id, category.Name, category.Slug, await db.Products.CountAsync(p => p.CategoryId == id, ct));
    }

    public async Task DeleteCategoryAsync(int id, CancellationToken ct)
    {
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound("category", id);
        var products = await db.Products.CountAsync(p => p.CategoryId == id, ct);
        if (products > 0) throw Conflict($"{category.Name} still has {products} product{(products == 1 ? "" : "s")}. Move them to another category first.");
        db.Categories.Remove(category);
        await SaveAsync(ct);
    }

    // ---------------- helpers ----------------

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static string Version(byte[] rowVersion) => Convert.ToBase64String(rowVersion);

    /// <summary>
    /// Tells EF which version the admin's page loaded. SaveChanges then writes UPDATE … WHERE Id = @id AND RowVersion = @version:
    /// if someone saved in between, that matches 0 rows and EF throws DbUpdateConcurrencyException (→ 409 in SaveAsync).
    /// </summary>
    private void ExpectVersion<T>(T entity, string version) where T : class
    {
        var bytes = new byte[8];
        if (!Convert.TryFromBase64String(version, bytes, out var written) || written != 8)
            throw CatalogException.Invalid("version", "Send back the version you loaded, unchanged.");
        db.Entry(entity).Property("RowVersion").OriginalValue = bytes;
    }

    private async Task EnsureCategoryAsync(int categoryId, CancellationToken ct)
    {
        if (!await db.Categories.AnyAsync(c => c.Id == categoryId, ct))
            throw CatalogException.Invalid("categoryId", "Pick one of the categories.");
    }

    private static string SlugOrFromName(string? slug, string name, string field, int maxLength = 200)
    {
        var result = string.IsNullOrWhiteSpace(slug) ? Slugify(name, maxLength) : slug.Trim();
        if (result.Length == 0) throw CatalogException.Invalid(field, "Give the slug yourself: the name has no letters or digits to make one from.");
        return result;
    }

    private static string NormalizeSku(string sku) => sku.Trim().ToUpperInvariant();

    private static decimal Cents(decimal price) =>
        decimal.Round(price, 2) == price ? price : throw CatalogException.Invalid("price", "Use at most 2 decimals.");

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The database has the last word. A unique index violation (two admins taking one slug at the same moment)
    /// and a stale version both become a 409, never a 500.
    /// </summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Conflict("Someone changed this while you were editing. Reload to see their changes, then make yours again.");
        }
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 } sql)
        {
            throw Conflict(sql.Message switch
            {
                var m when m.Contains("IX_ProductVariants_Sku") => "That SKU is already used by another variant.",
                var m when m.Contains("IX_Categories_Slug") => "Another category already has that slug.",
                _ => "Another product already has that slug.",
            });
        }
    }

    private static CatalogException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    private static CatalogException NotFound(string what, int id) => new(StatusCodes.Status404NotFound, $"No {what} {id}.");
}
