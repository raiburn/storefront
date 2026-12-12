using Storefront.Api.Common;

namespace Storefront.Api.Payments;

/// <summary>
/// What pays for the order. The card itself never reaches our server: Stripe.js turns it into a payment method
/// in the browser. A closed set of two cases: the private constructor means no other class can derive from it.
/// </summary>
public abstract record PaymentSource
{
    private PaymentSource() { }

    /// <summary>A card the shopper just entered (Stripe's <c>pm_…</c>): create a payment and confirm it.</summary>
    public sealed record Method(string Id) : PaymentSource;

    /// <summary>A payment that waited for 3-D Secure (<c>pi_…</c>): the bank said yes, now confirm it.</summary>
    public sealed record Intent(string Id) : PaymentSource;
}

/// <summary>
/// IdempotencyKey: the provider keeps one result per key, so a retried request can't charge twice.
/// CustomerId: the payment is tagged with it, so a 3-D Secure payment can only finish the order of whoever started it.
/// </summary>
public record ChargeRequest(decimal Amount, string Currency, PaymentSource Source, string IdempotencyKey, string Description, string CustomerId);

/// <summary>The three ways a charge can end, as a closed hierarchy (in TS: a union with a <c>kind</c> field).</summary>
public abstract record ChargeResult
{
    private ChargeResult() { }

    public sealed record Approved(string PaymentId) : ChargeResult;
    public sealed record Declined(string Reason) : ChargeResult;
    /// <summary>The bank wants the shopper to confirm (3-D Secure). The page shows the challenge with ClientSecret.</summary>
    public sealed record NeedsAction(string PaymentIntentId, string ClientSecret) : ChargeResult;
}

/// <summary>The provider can't be reached or is failing. Nothing new was charged or refunded: a 503, not a 500.</summary>
public class PaymentUnavailableException(Exception? inner = null)
    : AppException(StatusCodes.Status503ServiceUnavailable, "Payments are unavailable right now. Nothing was charged or refunded. Try again in a minute.", inner: inner);

/// <summary>
/// Everything the order code knows about payments. Two implementations: <see cref="FakePaymentGateway"/> (tests, CI,
/// local without keys) and <see cref="StripePaymentGateway"/>, picked by <c>Payments:Provider</c>.
/// </summary>
public interface IPaymentGateway
{
    Task<ChargeResult> ChargeAsync(ChargeRequest request, CancellationToken ct);

    /// <summary>Refunds a charge in full and returns the refund's id. Refunding twice returns the same refund.</summary>
    Task<string> RefundAsync(string paymentId, CancellationToken ct);

    /// <summary>Where an admin can see this payment at the provider, if anywhere.</summary>
    string? DashboardUrl(string paymentId);
}
