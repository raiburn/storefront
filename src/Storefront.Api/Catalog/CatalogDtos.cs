namespace Storefront.Api.Catalog;

public record CategoryDto(int Id, string Name, string Slug, int ProductCount);

public record ProductSummaryDto(
    int Id,
    string Name,
    string Slug,
    string CategorySlug,
    string? ImageUrl,
    decimal MinPrice,
    decimal MaxPrice,
    bool InStock);

public record VariantDto(int Id, string Sku, string Name, decimal Price, int Stock);

public record ProductDetailDto(
    int Id,
    string Name,
    string Slug,
    string Description,
    CategoryDto Category,
    string? ImageUrl,
    IReadOnlyList<VariantDto> Variants);

public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public enum ProductSort { Newest, PriceAsc, PriceDesc, Name }

public class ProductQuery
{
    /// <summary>Matches product name or description.</summary>
    public string? Search { get; set; }
    public string? Category { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public bool InStockOnly { get; set; }
    public ProductSort Sort { get; set; } = ProductSort.Newest;
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}
