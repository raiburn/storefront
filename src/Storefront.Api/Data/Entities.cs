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
    /// <summary>Only active products show in the shop. Admin-created ones start inactive; nothing is ever deleted.</summary>
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Last admin edit; null until the first one.</summary>
    public DateTime? UpdatedAt { get; set; }
    /// <summary>Sent to the admin page as its "version" and back on save, so a stale edit fails instead of overwriting.</summary>
    public byte[] RowVersion { get; set; } = [];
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
    /// <summary>A retired variant: not shown or sold, kept for the ledger and past orders.</summary>
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public byte[] RowVersion { get; set; } = [];
    public List<InventoryLevel> Inventory { get; set; } = [];
}
