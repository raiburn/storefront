using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Storefront.Api.Data;
using Storefront.Api.Payments;

namespace Storefront.Api.Jobs;

/// <summary>What one run did, for the log.</summary>
public record MaintenanceResult(bool Ran, int GuestCartsDeleted = 0, int PaymentsMatched = 0, int PaymentsRefunded = 0, int PaymentsFailed = 0);

/// <summary>
/// The work the background job does. Scoped, like the DbContext it uses; MaintenanceJob makes a new scope per run.
/// Every step is safe to run twice, and RunOnceAsync takes an SQL Server lock so two copies of the API don't.
/// </summary>
public class MaintenanceService(StoreDbContext db, IPaymentGateway payments, TimeProvider clock, IOptions<JobsOptions> options,
    ILogger<MaintenanceService> log)
{
    /// <summary>The application lock's name. Any string works; every copy of the API must use the same one.</summary>
    public const string LockName = "storefront-maintenance";

    private const int RefundBatchSize = 50;
    private readonly JobsOptions _options = options.Value;

    /// <summary>
    /// One run: both steps, under an application lock. If another copy of the API holds the lock, nothing runs and
    /// Ran is false: that copy is doing the work right now.
    /// </summary>
    public async Task<MaintenanceResult> RunOnceAsync(CancellationToken ct)
    {
        // a Session lock lives as long as the connection, so EF must keep using this one connection until we release it
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await TryLockAsync(ct)) return new MaintenanceResult(Ran: false);
            try
            {
                var carts = await DeleteOldGuestCartsAsync(ct);
                var (matched, refunded, failed) = await ResolveUnmatchedPaymentsAsync(ct);
                return new MaintenanceResult(true, carts, matched, refunded, failed);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"EXEC sp_releaseapplock @Resource = {LockName}, @LockOwner = 'Session'", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// sp_getapplock with a 0 ms timeout: take the lock now or give up. It returns 0 or 1 when granted, a negative
    /// number when not. The result comes back through a SELECT because SqlQuery reads rows, not return values.
    /// ToListAsync, not SingleAsync: Single makes EF wrap the SQL in "SELECT TOP 2 … FROM (…)", and a batch with
    /// DECLARE and EXEC can't be wrapped. ToList sends the SQL as written; Single() then runs in memory.
    /// </summary>
    private async Task<bool> TryLockAsync(CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<int>($"""
            DECLARE @result int;
            EXEC @result = sp_getapplock @Resource = {LockName}, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
            SELECT @result AS [Value];
            """).ToListAsync(ct);
        return rows.Single() >= 0;
    }

    /// <summary>One DELETE for all of them; the database's cascade removes their items. Customers' carts are never touched.</summary>
    public async Task<int> DeleteOldGuestCartsAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-_options.GuestCartDays);
        var deleted = await db.Carts.Where(c => c.UserId == null && c.UpdatedAt < cutoff).ExecuteDeleteAsync(ct);
        if (deleted > 0) log.LogInformation("Deleted {Count} guest carts untouched since {Cutoff:u}", deleted, cutoff);
        return deleted;
    }

    /// <summary>
    /// Payments Stripe took that no order had when the webhook came. After the wait, either the order turned up
    /// (checkout just hadn't committed) or the money goes back. One failure doesn't stop the rest: it stays open and
    /// is tried again next run. Each row is saved on its own, so a crash loses at most one, and refunding that one
    /// again is safe (the gateway's idempotency key gives back the same refund).
    /// </summary>
    public async Task<(int Matched, int Refunded, int Failed)> ResolveUnmatchedPaymentsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var cutoff = now.AddMinutes(-_options.UnmatchedPaymentMinutes);
        var due = await db.UnmatchedPayments
            .Where(u => u.ResolvedAt == null && u.CreatedAt <= cutoff)
            .OrderBy(u => u.CreatedAt)
            .Take(RefundBatchSize)
            .ToListAsync(ct);

        int matched = 0, refunded = 0, failed = 0;
        foreach (var payment in due)
        {
            if (await db.Orders.AnyAsync(o => o.PaymentId == payment.PaymentIntentId, ct))
            {
                payment.ResolvedAt = now;
                matched++;
            }
            else
            {
                try
                {
                    payment.RefundId = await payments.RefundAsync(payment.PaymentIntentId, ct);
                    payment.ResolvedAt = now;
                    refunded++;
                    log.LogWarning("Refunded payment {PaymentIntentId} ({Amount} {Currency}): no order had it after {Minutes} minutes",
                        payment.PaymentIntentId, payment.Amount, payment.Currency, _options.UnmatchedPaymentMinutes);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failed++;
                    log.LogError(e, "Couldn't refund unmatched payment {PaymentIntentId}; trying again next run", payment.PaymentIntentId);
                    continue;
                }
            }
            await db.SaveChangesAsync(ct);
        }
        return (matched, refunded, failed);
    }
}
