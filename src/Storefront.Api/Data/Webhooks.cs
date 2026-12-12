namespace Storefront.Api.Data;

/// <summary>
/// A Stripe webhook event we have handled. Stripe delivers "at least once", so the same <c>evt_…</c> can arrive
/// twice, even at the same moment. Its id is the primary key and is saved in the same transaction as the changes it
/// made: a second copy fails on the key and changes nothing.
/// </summary>
public class StripeEvent
{
    public required string Id { get; set; }
    public required string Type { get; set; }
    public DateTime ReceivedAt { get; set; }
}

/// <summary>
/// A charge Stripe says succeeded that no order has: money taken without an order. The webhook can arrive before
/// checkout's transaction commits, so it's only recorded here. The background job refunds it if there's still no
/// order 15 minutes after <see cref="CreatedAt"/>.
/// </summary>
public class UnmatchedPayment
{
    public required string PaymentIntentId { get; set; }
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    /// <summary>When Stripe created the payment.</summary>
    public DateTime CreatedAt { get; set; }
    /// <summary>Set when the job refunds it.</summary>
    public string? RefundId { get; set; }
    /// <summary>Set when it's dealt with: refunded, or an order turned out to have it after all.</summary>
    public DateTime? ResolvedAt { get; set; }
}
