using System.ComponentModel.DataAnnotations;
using Storefront.Api.Carts;
using Storefront.Api.Data;

namespace Storefront.Api.Orders;

/// <summary>What checkout would cost right now. CanPlaceOrder is false for an empty cart or one with problems.</summary>
public record CheckoutQuoteDto(CartDto Cart, decimal Subtotal, decimal ShippingCost, decimal Total, string Currency, decimal FreeShippingFrom, bool CanPlaceOrder);

/// <summary>Used both ways: typed at checkout, and shown on the order.</summary>
public record AddressDto(
    [Required, StringLength(100)] string FullName,
    [Required, StringLength(200)] string Line1,
    [StringLength(200)] string? Line2,
    [Required, StringLength(100)] string City,
    [Required, StringLength(100)] string State,
    [Required, StringLength(20)] string PostalCode,
    [Required, StringLength(100)] string Country,
    [Required, StringLength(30), RegularExpression(@"^\+?[\d\s\-().]{7,30}$", ErrorMessage = "Use a phone number with digits.")] string Phone);

public record CardDto(
    [Required, RegularExpression(@"^[\d ]{12,23}$", ErrorMessage = "Use the card number's digits.")] string Number,
    [Range(1, 12)] int ExpMonth,
    [Range(2000, 2100)] int ExpYear,
    [Required, RegularExpression(@"^\d{3,4}$", ErrorMessage = "Use the 3 or 4 digits on the back.")] string Cvc);

/// <summary>ExpectedTotal is the total the shopper was shown; if the server's differs, nothing happens (409).</summary>
public record PlaceOrderRequest([Required] AddressDto Address, [Required] CardDto Payment, [Range(0, 1_000_000)] decimal ExpectedTotal);

public record OrderLineDto(string Sku, string ProductName, string VariantName, string? ProductSlug, decimal UnitPrice, int Quantity, decimal LineTotal);

public record OrderEventDto(OrderStatus Status, DateTime At, string? Note);

public record OrderDto(
    string Number,
    OrderStatus Status,
    DateTime PlacedAt,
    string Currency,
    decimal Subtotal,
    decimal ShippingCost,
    decimal Total,
    int ItemCount,
    IReadOnlyList<OrderLineDto> Lines,
    AddressDto Address,
    IReadOnlyList<OrderEventDto> Events,
    DateTime? ShippedAt,
    string? Carrier,
    string? TrackingNumber,
    bool CanCancel);

public record OrderSummaryDto(string Number, OrderStatus Status, DateTime PlacedAt, int ItemCount, decimal Total, string Currency);

// ---------------- admin ----------------

/// <summary>One row of the admin order list: like the customer's, plus whose order it is.</summary>
public record AdminOrderSummaryDto(string Number, OrderStatus Status, DateTime PlacedAt, string CustomerEmail, int ItemCount, decimal Total, string Currency);

/// <summary>
/// The customer's view of the order, wrapped with what only the store sees. Composition instead of copying
/// OrderDto's twenty fields: the web app reuses its order components on `order`.
/// </summary>
public record AdminOrderDto(OrderDto Order, string CustomerEmail, string Warehouse, string? PaymentId, string? RefundId, bool CanShip);

/// <summary>Both optional: a blank value is stored as no value.</summary>
public record ShipOrderRequest(
    [StringLength(StoreDbContext.MaxCarrierLength)] string? Carrier,
    [StringLength(StoreDbContext.MaxTrackingNumberLength)] string? TrackingNumber);

/// <summary>[Required] also rejects a reason that is only spaces.</summary>
public record AdminCancelRequest([Required, StringLength(AdminCancelRequest.MaxReasonLength)] string Reason)
{
    /// <summary>Leaves room in the 200-character event note for "Cancelled by the store: … Payment refunded."</summary>
    public const int MaxReasonLength = 140;
}
