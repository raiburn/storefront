namespace Storefront.Api.Data;

/// <summary>Where an order is in its life. Stored as text. Paid → Shipped (an admin) or Paid → Cancelled (customer or admin).</summary>
public enum OrderStatus
{
    /// <summary>Placed and paid; its stock is reserved in the almacén that ships it.</summary>
    Paid,
    /// <summary>Left the almacén: the reservation became an Issue movement.</summary>
    Shipped,
    /// <summary>Cancelled before shipping: reservation released, payment refunded.</summary>
    Cancelled,
}

/// <summary>
/// A placed order. Everything the customer saw (names, prices, address) is copied in, so later changes
/// to the catalog never rewrite history.
/// </summary>
public class Order
{
    public int Id { get; set; }
    /// <summary>"SF-100001": SQL Server fills it from the OrderNumbers sequence on insert.</summary>
    public string Number { get; set; } = null!;
    public required string UserId { get; set; }
    public AppUser User { get; set; } = null!;
    public OrderStatus Status { get; set; } = OrderStatus.Paid;
    /// <summary>The almacén whose stock is reserved for this order (the fulfillment almacén when it was placed).</summary>
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public decimal Subtotal { get; set; }
    public decimal ShippingCost { get; set; }
    public decimal Total { get; set; }
    public required string Currency { get; set; }
    /// <summary>A complex type: its fields are columns of the Orders table (Address_City…), not a table of their own.</summary>
    public required ShippingAddress Address { get; set; }
    /// <summary>The payment gateway's reference for the charge.</summary>
    public string? PaymentId { get; set; }
    public string? RefundId { get; set; }
    /// <summary>Set by a Stripe <c>refund.failed</c> webhook: the refund didn't reach the customer and someone must act.</summary>
    public string? RefundFailure { get; set; }
    /// <summary>A chargeback, from Stripe's <c>charge.dispute.*</c> webhooks (<c>du_…</c>). Null when there's none.</summary>
    public string? DisputeId { get; set; }
    /// <summary>Stripe's word for it: needs_response, under_review, won, lost… See <see cref="Disputes.IsOpen"/>.</summary>
    public string? DisputeStatus { get; set; }
    /// <summary>When Stripe created the event that set <see cref="DisputeStatus"/>, so an older event arriving late can't overwrite it.</summary>
    public DateTime? DisputeUpdatedAt { get; set; }
    /// <summary>Set when an admin marks the order shipped; a check constraint keeps it in step with Status.</summary>
    public DateTime? ShippedAt { get; set; }
    /// <summary>Free text typed by the admin when shipping ("DHL"). Optional.</summary>
    public string? Carrier { get; set; }
    public string? TrackingNumber { get; set; }
    /// <summary>From the Idempotency-Key header. Unique per customer: the same key can only ever make one order.</summary>
    public required string IdempotencyKey { get; set; }
    public DateTime PlacedAt { get; set; } = DateTime.UtcNow;
    public byte[] RowVersion { get; set; } = [];
    public List<OrderLine> Lines { get; set; } = [];
    public List<OrderEvent> Events { get; set; } = [];
}

/// <summary>A shipping address as typed at checkout.</summary>
public class ShippingAddress
{
    public required string FullName { get; set; }
    public required string Line1 { get; set; }
    public string? Line2 { get; set; }
    public required string City { get; set; }
    public required string State { get; set; }
    public required string PostalCode { get; set; }
    public required string Country { get; set; }
    public required string Phone { get; set; }
}

/// <summary>One line of an order: a snapshot of the variant as sold. The key is (OrderId, LineNumber).</summary>
public class OrderLine
{
    public int OrderId { get; set; }
    public Order Order { get; set; } = null!;
    public int LineNumber { get; set; }
    /// <summary>Null once the variant is deleted; the snapshot below keeps the line readable.</summary>
    public int? VariantId { get; set; }
    public ProductVariant? Variant { get; set; }
    public required string Sku { get; set; }
    public required string ProductName { get; set; }
    public required string VariantName { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
}

/// <summary>A status change, for the order's timeline. Only ever inserted, like the stock ledger.</summary>
public class OrderEvent
{
    public long Id { get; set; }
    public int OrderId { get; set; }
    public Order Order { get; set; } = null!;
    public OrderStatus Status { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string? Note { get; set; }
    /// <summary>The admin who made this change. Null when the customer did it (placing or cancelling their own order).</summary>
    public string? ById { get; set; }
    public AppUser? By { get; set; }
}

/// <summary>Stripe's dispute statuses, and which ones still need the store to hold the goods.</summary>
public static class Disputes
{
    /// <summary>Statuses where the outcome is decided. Every other status (needs_response, under_review, the warning_… ones) is open.</summary>
    /// <remarks>Public so EF can turn <c>Closed.Contains(o.DisputeStatus)</c> in a query into SQL's <c>IN (…)</c>.</remarks>
    public static readonly string[] Closed = ["won", "lost", "warning_closed", "prevented"];

    public static bool IsOpen(string? status) => status is not null && !Closed.Contains(status);
}
