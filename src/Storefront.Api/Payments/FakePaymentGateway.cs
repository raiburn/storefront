using System.Collections.Concurrent;

namespace Storefront.Api.Payments;

/// <summary>
/// A pretend provider for tests, CI and local work without Stripe keys. It answers to Stripe's own test payment
/// methods (<c>pm_card_visa</c> approves, <c>pm_card_chargeDeclined</c> declines…), so tests read the same for both.
/// Keeps its charges in memory (a singleton), so it forgets them when the API restarts. A real provider remembers
/// every charge, so a refund for a charge this fake made before a restart (any "fake_ch_" id) still succeeds.
/// </summary>
public class FakePaymentGateway : IPaymentGateway
{
    public const string Visa = "pm_card_visa";
    public const string Declined = "pm_card_chargeDeclined";
    public const string InsufficientFunds = "pm_card_chargeDeclinedInsufficientFunds";
    public const string ExpiredCard = "pm_card_chargeDeclinedExpiredCard";
    public const string AuthenticationRequired = "pm_card_authenticationRequired";
    public const string ChargePrefix = "fake_ch_";
    public const string IntentPrefix = "pi_fake_";

    public record Charge(string Id, decimal Amount, string Currency, PaymentSource Source, string IdempotencyKey);
    private record PendingIntent(decimal Amount, string Currency, string CustomerId);

    private readonly ConcurrentDictionary<string, ChargeResult> _byKey = new();
    private readonly ConcurrentDictionary<string, Charge> _charges = new();
    private readonly ConcurrentDictionary<string, string> _refunds = new();
    private readonly ConcurrentDictionary<string, PendingIntent> _waitingForBank = new();

    /// <summary>For tests: what was charged and refunded.</summary>
    public IReadOnlyCollection<Charge> Charges => _charges.Values.ToList();
    public bool WasRefunded(string paymentId) => _refunds.ContainsKey(paymentId);

    public Task<ChargeResult> ChargeAsync(ChargeRequest request, CancellationToken ct) =>
        // GetOrAdd: the same key gets the first answer back, whatever it was, without charging again
        Task.FromResult(_byKey.GetOrAdd(request.IdempotencyKey, _ => Decide(request)));

    public Task<string> RefundAsync(string paymentId, CancellationToken ct)
    {
        if (!_charges.ContainsKey(paymentId) && !paymentId.StartsWith(ChargePrefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"No charge {paymentId}.");
        return Task.FromResult(_refunds.GetOrAdd(paymentId, _ => "fake_re_" + NewId()));
    }

    public string? DashboardUrl(string paymentId) => null;

    private ChargeResult Decide(ChargeRequest request)
    {
        switch (request.Source)
        {
            case PaymentSource.Method { Id: Visa or "pm_card_mastercard" }:
                return Approve(request);
            case PaymentSource.Method { Id: Declined }:
                return new ChargeResult.Declined("Your card was declined.");
            case PaymentSource.Method { Id: InsufficientFunds }:
                return new ChargeResult.Declined("Your card has insufficient funds.");
            case PaymentSource.Method { Id: ExpiredCard }:
                return new ChargeResult.Declined("Your card has expired.");
            case PaymentSource.Method { Id: AuthenticationRequired }:
                var intentId = IntentPrefix + NewId();
                _waitingForBank[intentId] = new PendingIntent(request.Amount, request.Currency, request.CustomerId);
                return new ChargeResult.NeedsAction(intentId, intentId + "_secret_fake");
            case PaymentSource.Intent { Id: var id }
                when _waitingForBank.TryGetValue(id, out var pending)
                     && pending == new PendingIntent(request.Amount, request.Currency, request.CustomerId) // records compare by value
                     && _waitingForBank.TryRemove(id, out _): // only once: a confirmed payment can't pay for a second order
                return Approve(request);
            case PaymentSource.Intent:
                return new ChargeResult.Declined("This payment doesn't match your order any more. Enter your card again.");
            default:
                return new ChargeResult.Declined("This is a test store. Choose one of the test outcomes.");
        }
    }

    private ChargeResult.Approved Approve(ChargeRequest request)
    {
        var charge = new Charge(ChargePrefix + NewId(), request.Amount, request.Currency, request.Source, request.IdempotencyKey);
        _charges[charge.Id] = charge;
        return new ChargeResult.Approved(charge.Id);
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..16];
}
