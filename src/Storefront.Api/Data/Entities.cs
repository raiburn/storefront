namespace Storefront.Api.Data;

public class Category
{
    public int Id { get; set; }
    public required string Name { get; set; }
    /// <summary>URL name, e.g. "outerwear". Unique.</summary>
    public required string Slug { get; set; }
    public List<Product> Products { get; set; } = [];
}

public class Product
{
    public int Id { get; set; }
    public required string Name { get; set; }
    /// <summary>URL name, e.g. "canvas-work-jacket". Unique.</summary>
    public required string Slug { get; set; }
    public string Description { get; set; } = "";
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;
    public string? ImageUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<ProductVariant> Variants { get; set; } = [];
}

/// <summary>A sellable version of a product (size, color). Price lives here; stock lives per almacén in InventoryLevel.</summary>
public class ProductVariant
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    /// <summary>Stock keeping unit, e.g. "JKT-CNV-M-BRN". Unique.</summary>
    public required string Sku { get; set; }
    /// <summary>Shown to the customer, e.g. "M / Brown".</summary>
    public required string Name { get; set; }
    public decimal Price { get; set; }
    public List<InventoryLevel> Inventory { get; set; } = [];
}
