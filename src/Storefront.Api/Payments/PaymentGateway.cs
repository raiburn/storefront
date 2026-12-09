using System.Collections.Concurrent;

namespace Storefront.Api.Payments;

/// <summary>A card as typed at checkout. A real provider (Stripe) tokenizes it in the browser so it never reaches our server.</summary>
public record PaymentCard(string Number, int ExpMonth, int ExpYear, string Cvc);

/// <summary>
/// IdempotencyKey: the provider keeps one charge per key, so a retried request can't charge twice
/// (Stripe has the same header).
/// </summary>
public record ChargeRequest(decimal Amount, string Currency, PaymentCard Card, string IdempotencyKey, string Description);

public record ChargeResult(bool Approved, string? PaymentId, string? DeclineReason)
{
    public static ChargeResult Ok(string paymentId) => new(true, paymentId, null);
    public static ChargeResult Declined(string reason) => new(false, null, reason);
}

/// <summary>
/// Everything the order code knows about payments. The app registers <see cref="FakePaymentGateway"/>;
/// Stripe would be one more class implementing this, and nothing else would change.
/// </summary>
public interface IPaymentGateway
{
    Task<ChargeResult> ChargeAsync(ChargeRequest request, CancellationToken ct);
    /// <summary>Refunds a charge in full and returns the refund's id. Refunding twice returns the same refund.</summary>
    Task<string> RefundAsync(string paymentId, CancellationToken ct);
}

/// <summary>
/// A pretend provider with Stripe's test card numbers. Keeps its charges in memory (a singleton), so it forgets
/// them when the API restarts. A real provider remembers every charge, so a refund for a charge this fake made
/// before a restart (any "fake_ch_" id) still succeeds, as it would with Stripe.
/// </summary>
public class FakePaymentGateway(TimeProvider clock) : IPaymentGateway
{
    public const string ApprovedCard = "4242424242424242";
    public const string DeclinedCard = "4000000000000002";
    public const string InsufficientFundsCard = "4000000000009995";
    public const string ChargePrefix = "fake_ch_";

    public record Charge(string Id, decimal Amount, string Currency, string Last4, string IdempotencyKey);

    private readonly ConcurrentDictionary<string, ChargeResult> _byKey = new();
    private readonly ConcurrentDictionary<string, Charge> _charges = new();
    private readonly ConcurrentDictionary<string, string> _refunds = new();

    /// <summary>For tests: what was charged and refunded.</summary>
    public IReadOnlyCollection<Charge> Charges => _charges.Values.ToList();
    public bool WasRefunded(string paymentId) => _refunds.ContainsKey(paymentId);

    public Task<ChargeResult> ChargeAsync(ChargeRequest request, CancellationToken ct) =>
        // GetOrAdd: the same key gets the first answer back, approved or declined, without charging again
        Task.FromResult(_byKey.GetOrAdd(request.IdempotencyKey, _ => Decide(request)));

    public Task<string> RefundAsync(string paymentId, CancellationToken ct)
    {
        if (!_charges.ContainsKey(paymentId) && !paymentId.StartsWith(ChargePrefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"No charge {paymentId}.");
        return Task.FromResult(_refunds.GetOrAdd(paymentId, _ => "fake_re_" + Guid.NewGuid().ToString("N")[..16]));
    }

    private ChargeResult Decide(ChargeRequest request)
    {
        var number = new string(request.Card.Number.Where(char.IsDigit).ToArray());
        var now = clock.GetUtcNow();
        // a card is good through the last day of its expiry month
        if (request.Card.ExpYear < now.Year || (request.Card.ExpYear == now.Year && request.Card.ExpMonth < now.Month))
            return ChargeResult.Declined("Your card has expired.");

        switch (number)
        {
            case ApprovedCard:
                var charge = new Charge(ChargePrefix + Guid.NewGuid().ToString("N")[..16], request.Amount, request.Currency, number[^4..], request.IdempotencyKey);
                _charges[charge.Id] = charge;
                return ChargeResult.Ok(charge.Id);
            case DeclinedCard:
                return ChargeResult.Declined("Your card was declined.");
            case InsufficientFundsCard:
                return ChargeResult.Declined("Your card has insufficient funds.");
            default:
                return ChargeResult.Declined("This is a test store. Use card 4242 4242 4242 4242 (approves) or 4000 0000 0000 0002 (declines).");
        }
    }
}
