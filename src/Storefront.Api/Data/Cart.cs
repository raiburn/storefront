namespace Storefront.Api.Data;

/// <summary>
/// A shopping cart. A guest's cart is found by its Id (kept in the sf_cart cookie);
/// a signed-in customer's by UserId (one cart per customer, filtered unique index).
/// </summary>
public class Cart
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Null for a guest cart.</summary>
    public string? UserId { get; set; }
    public AppUser? User { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Last change; old guest carts get cleaned up by a scheduled job later.</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<CartItem> Items { get; set; } = [];
}

/// <summary>One line: a variant and how many. The key is (CartId, VariantId), so a variant can't appear twice.</summary>
public class CartItem
{
    public Guid CartId { get; set; }
    public Cart Cart { get; set; } = null!;
    public int VariantId { get; set; }
    public ProductVariant Variant { get; set; } = null!;
    public int Quantity { get; set; }
    /// <summary>The price when the line was added, to tell the shopper if it changed since.</summary>
    public decimal UnitPriceWhenAdded { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
