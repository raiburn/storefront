namespace Storefront.Api.Orders;

/// <summary>The "Checkout" configuration section. Prices include tax, so there is no tax setting.</summary>
public class CheckoutOptions
{
    public const string Section = "Checkout";

    public string Currency { get; set; } = "USD";
    public decimal FlatShipping { get; set; } = 5m;
    /// <summary>Orders whose subtotal reaches this ship free.</summary>
    public decimal FreeShippingFrom { get; set; } = 75m;

    public decimal ShippingFor(decimal subtotal) => subtotal == 0 || subtotal >= FreeShippingFrom ? 0m : FlatShipping;
}
