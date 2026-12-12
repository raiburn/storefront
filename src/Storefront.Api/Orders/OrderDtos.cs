using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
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

/// <summary>
/// How the order is paid: a payment method Stripe.js made from the card (<c>pm_…</c>), or, after 3-D Secure, the
/// payment that waited for the bank (<c>pi_…</c>). Never card numbers: an unknown field (say "number") is a 400,
/// so a page that still sends card data fails loudly instead of the API quietly ignoring it.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record PaymentDto(
    [RegularExpression(@"^pm_[A-Za-z0-9_]{1,200}$", ErrorMessage = "Use a payment method id from Stripe (pm_…).")] string? PaymentMethodId,
    [RegularExpression(@"^pi_[A-Za-z0-9_]{1,200}$", ErrorMessage = "Use a payment id from Stripe (pi_…).")] string? PaymentIntentId) : IValidatableObject
{
    /// <summary>Runs after the attributes pass: rules about two fields together.</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if ((PaymentMethodId is null) == (PaymentIntentId is null))
            yield return new ValidationResult("Send either a paymentMethodId or a paymentIntentId.", [nameof(PaymentMethodId)]);
    }
}

/// <summary>ExpectedTotal is the total the shopper was shown; if the server's differs, nothing happens (409).</summary>
public record PlaceOrderRequest([Required] AddressDto Address, [Required] PaymentDto Payment, [Range(0, 1_000_000)] decimal ExpectedTotal);

/// <summary>Which payment form the checkout page shows. The secret key never leaves the server.</summary>
public record PaymentConfigDto(string Provider, string? PublishableKey, bool TestMode);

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
/// <summary>DisputeStatus is Stripe's word (needs_response, won…); DisputeOpen says whether the goods must be held.</summary>
public record AdminOrderSummaryDto(string Number, OrderStatus Status, DateTime PlacedAt, string CustomerEmail, int ItemCount, decimal Total, string Currency,
    string? DisputeStatus, bool DisputeOpen);

/// <summary>
/// The customer's view of the order, wrapped with what only the store sees. Composition instead of copying
/// OrderDto's twenty fields: the web app reuses its order components on `order`.
/// </summary>
public record AdminOrderDto(OrderDto Order, string CustomerEmail, string Warehouse, string? PaymentId, string? PaymentUrl, string? RefundId, bool CanShip,
    string? DisputeId, string? DisputeStatus, bool DisputeOpen, string? DisputeUrl, string? RefundFailure);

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
