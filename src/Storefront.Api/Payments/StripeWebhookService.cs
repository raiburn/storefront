using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Storefront.Api.Data;
using Storefront.Api.Orders;
using Stripe;

namespace Storefront.Api.Payments;

/// <summary>What happened to one webhook event. Every outcome is a 200 for Stripe: only an exception makes it retry.</summary>
public enum WebhookOutcome
{
    /// <summary>Changed something (or confirmed nothing needed changing) and was saved in StripeEvents.</summary>
    Handled,
    /// <summary>This evt_… was handled before. Stripe delivers at least once, so this is normal.</summary>
    Duplicate,
    /// <summary>A type we don't act on, or a payment that isn't ours. Not saved.</summary>
    Ignored,
}

/// <summary>
/// Acts on Stripe's webhook events. The signature was already checked by the controller, so the event is Stripe's.
/// Each event runs in one transaction that starts by saving its id: a second copy, even one arriving at the same
/// moment, waits on that primary key and then fails with a duplicate-key error instead of acting twice.
/// </summary>
public class StripeWebhookService(StoreDbContext db, OrderService orders, TimeProvider clock, ILogger<StripeWebhookService> log)
{
    private static readonly HashSet<string> Types =
    [
        EventTypes.ChargeRefunded,
        EventTypes.ChargeDisputeCreated,
        EventTypes.ChargeDisputeUpdated,
        EventTypes.ChargeDisputeClosed,
        EventTypes.RefundFailed,
        EventTypes.PaymentIntentSucceeded,
    ];

    public async Task<WebhookOutcome> HandleAsync(Event e, CancellationToken ct)
    {
        if (!Types.Contains(e.Type)) return WebhookOutcome.Ignored;

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // 1. claim the event: from here until commit, a second copy blocks on this key
            db.StripeEvents.Add(new StripeEvent { Id = e.Id, Type = e.Type, ReceivedAt = clock.GetUtcNow().UtcDateTime });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                return WebhookOutcome.Duplicate;
            }

            // 2. act on it. The pattern checks the type of data.object too: Stripe.net picked the class from its "object" field
            var handled = (e.Type, e.Data.Object) switch
            {
                (EventTypes.ChargeRefunded, Charge charge) => await ChargeRefundedAsync(charge, ct),
                (EventTypes.ChargeDisputeCreated or EventTypes.ChargeDisputeUpdated or EventTypes.ChargeDisputeClosed, Dispute dispute)
                    => await DisputeAsync(e, dispute, ct),
                (EventTypes.RefundFailed, Refund refund) => await RefundFailedAsync(refund, ct),
                (EventTypes.PaymentIntentSucceeded, PaymentIntent intent) => await PaymentSucceededAsync(intent, ct),
                _ => false,
            };
            if (!handled) return WebhookOutcome.Ignored; // disposing tx rolls the claim back: nothing is kept

            // 3. the changes and the claim commit together, or neither does
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return WebhookOutcome.Handled;
        });
    }

    /// <summary>A refund made anywhere, including the one our own cancel just made (then the order is already Cancelled).</summary>
    private async Task<bool> ChargeRefundedAsync(Charge charge, CancellationToken ct)
    {
        var order = await FindAsync(charge.PaymentIntentId, ct);
        if (order is null) return false;
        if (order.Status == OrderStatus.Cancelled) return true; // the echo of our own refund

        // since API version 2022-11-15 a charge in an event may not list its refunds; the id is then left empty
        var refundId = charge.Refunds?.Data?.FirstOrDefault()?.Id;
        if (!charge.Refunded)
        {
            Note(order, $"Stripe: Partial refund of {charge.AmountRefunded / 100m:0.00} {order.Currency} made in Stripe.");
            return true;
        }

        order.RefundId = refundId ?? order.RefundId;
        if (order.Status == OrderStatus.Paid)
        {
            await orders.ReleaseReservationAsync(order, ct);
            order.Status = OrderStatus.Cancelled;
            Note(order, "Stripe: Refunded in Stripe. Order cancelled and its stock released.");
        }
        else
        {
            Note(order, "Stripe: Refunded in Stripe after shipping.");
        }
        log.LogWarning("Order {OrderNumber} was refunded outside the store (status now {Status})", order.Number, order.Status);
        return true;
    }

    /// <summary>
    /// Events can arrive in any order, so each one carries the time Stripe created it. One older than what's stored
    /// is still marked handled (it's not an error), but doesn't overwrite the newer status.
    /// </summary>
    private async Task<bool> DisputeAsync(Event e, Dispute dispute, CancellationToken ct)
    {
        var order = await FindAsync(dispute.PaymentIntentId, ct);
        if (order is null) return false;
        if (order.DisputeUpdatedAt is { } last && last > e.Created) return true;

        var wasOpen = Disputes.IsOpen(order.DisputeStatus);
        order.DisputeId = dispute.Id;
        order.DisputeStatus = dispute.Status;
        order.DisputeUpdatedAt = e.Created;
        Note(order, (wasOpen, Disputes.IsOpen(dispute.Status)) switch
        {
            (false, true) => $"Stripe: the payment was disputed ({dispute.Reason ?? "no reason given"}). Don't ship until it's resolved.",
            (true, false) => $"Stripe: dispute closed ({dispute.Status}).",
            _ => $"Stripe: dispute is now {dispute.Status}.",
        });
        log.LogWarning("Order {OrderNumber}: dispute {DisputeId} is {DisputeStatus}", order.Number, dispute.Id, dispute.Status);
        return true;
    }

    private async Task<bool> RefundFailedAsync(Refund refund, CancellationToken ct)
    {
        var order = await FindAsync(refund.PaymentIntentId, ct);
        if (order is null) return false;

        var reason = refund.FailureReason ?? "unknown";
        order.RefundFailure = OrderService.Clip(reason);
        Note(order, $"Stripe: Refund failed ({reason}). Refund the customer another way.");
        log.LogError("Order {OrderNumber}: refund {RefundId} failed: {Reason}", order.Number, refund.Id, reason);
        return true;
    }

    /// <summary>
    /// Every checkout makes one of these. Normally its order exists. If not, the money may have been taken without an
    /// order (a payment that finished after checkout gave up), or checkout simply hasn't committed yet: it's recorded,
    /// and the background job refunds it if there's still no order 15 minutes later.
    /// </summary>
    private async Task<bool> PaymentSucceededAsync(PaymentIntent intent, CancellationToken ct)
    {
        if (!intent.Metadata.ContainsKey(StripePaymentGateway.CustomerKey)) return false; // made by something else on this account
        if (await db.Orders.AnyAsync(o => o.PaymentId == intent.Id, ct)) return true;
        if (await db.UnmatchedPayments.AnyAsync(u => u.PaymentIntentId == intent.Id, ct)) return true;

        db.UnmatchedPayments.Add(new UnmatchedPayment
        {
            PaymentIntentId = intent.Id,
            Amount = intent.Amount / 100m,
            Currency = intent.Currency.ToUpperInvariant(),
            CreatedAt = intent.Created,
        });
        log.LogWarning("Payment {PaymentIntentId} succeeded but no order has it yet", intent.Id);
        return true;
    }

    private Task<Order?> FindAsync(string? paymentIntentId, CancellationToken ct) =>
        paymentIntentId is null
            ? Task.FromResult<Order?>(null)
            : db.Orders.Include(o => o.Lines).SingleOrDefaultAsync(o => o.PaymentId == paymentIntentId, ct);

    private void Note(Order order, string note) =>
        order.Events.Add(new OrderEvent { Status = order.Status, At = clock.GetUtcNow().UtcDateTime, Note = OrderService.Clip(note) });
}
