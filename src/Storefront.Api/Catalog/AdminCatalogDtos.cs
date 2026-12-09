using System.ComponentModel.DataAnnotations;

namespace Storefront.Api.Catalog;

/// <summary>The formats the database's check constraints enforce, checked first here for a friendly 400.</summary>
public static class CatalogFormats
{
    /// <summary>"canvas-work-jacket": lowercase letters and digits, single dashes between them.</summary>
    public const string Slug = "^[a-z0-9]+(-[a-z0-9]+)*$";
    /// <summary>"JKT-CNV-M-BRN". Lowercase is accepted on input and stored in uppercase.</summary>
    public const string SkuInput = @"^\s*[A-Za-z0-9-]+\s*$";
    public const string SlugMessage = "Use lowercase letters, digits and single dashes, e.g. canvas-work-jacket.";
    public const string SkuMessage = "Use letters, digits and dashes, e.g. JKT-CNV-M-BRN.";
}

public enum AdminProductStatus { Active, Inactive }

public class AdminProductQuery
{
    public int? CategoryId { get; set; }
    public AdminProductStatus? Status { get; set; }
    /// <summary>Matches the product's name or slug, or any of its variants' SKUs.</summary>
    public string? Q { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

/// <summary>Prices and stock count active variants only: what the shop would show. Null prices = nothing on sale.</summary>
public record AdminProductSummaryDto(
    int Id, string Name, string Slug, string Category, bool IsActive, int VariantCount, decimal? MinPrice, decimal? MaxPrice, int Available, DateTime CreatedAt);

/// <summary>Version is the row's rowversion in base64: send it back unchanged with the edit.</summary>
public record AdminVariantDto(int Id, string Sku, string Name, decimal Price, bool IsActive, int Available, bool SkuLocked, string Version);

public record AdminProductDto(
    int Id,
    string Name,
    string Slug,
    string Description,
    int CategoryId,
    string? ImageUrl,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    IReadOnlyList<AdminVariantDto> Variants,
    string Version);

/// <summary>A blank slug is made from the name.</summary>
public record CreateProductRequest(
    [Required, StringLength(200)] string Name,
    [StringLength(200), RegularExpression(CatalogFormats.Slug, ErrorMessage = CatalogFormats.SlugMessage)] string? Slug,
    [StringLength(4000)] string? Description,
    [Range(1, int.MaxValue)] int CategoryId,
    [StringLength(500), Url] string? ImageUrl);

public record UpdateProductRequest(
    [Required, StringLength(200)] string Name,
    [StringLength(200), RegularExpression(CatalogFormats.Slug, ErrorMessage = CatalogFormats.SlugMessage)] string? Slug,
    [StringLength(4000)] string? Description,
    [Range(1, int.MaxValue)] int CategoryId,
    [StringLength(500), Url] string? ImageUrl,
    bool IsActive,
    [Required] string Version);

public record CreateVariantRequest(
    [Required, StringLength(64), RegularExpression(CatalogFormats.SkuInput, ErrorMessage = CatalogFormats.SkuMessage)] string Sku,
    [Required, StringLength(100)] string Name,
    [Range(typeof(decimal), "0", "99999999.99")] decimal Price);

public record UpdateVariantRequest(
    [Required, StringLength(64), RegularExpression(CatalogFormats.SkuInput, ErrorMessage = CatalogFormats.SkuMessage)] string Sku,
    [Required, StringLength(100)] string Name,
    [Range(typeof(decimal), "0", "99999999.99")] decimal Price,
    bool IsActive,
    [Required] string Version);

public record AdminCategoryDto(int Id, string Name, string Slug, int ProductCount);

public record CategoryRequest(
    [Required, StringLength(100)] string Name,
    [StringLength(100), RegularExpression(CatalogFormats.Slug, ErrorMessage = CatalogFormats.SlugMessage)] string? Slug);
