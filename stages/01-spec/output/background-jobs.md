# Spec: background jobs (guest-cart cleanup and orphan refunds)

Status: **approved 2026-12-12**.

## Goal
Two pieces of work don't belong to any request, so nothing does them today:
1. **Guest carts pile up.** Every visitor who adds something without signing in leaves a cart. The cookie expires after 30 days, but the rows stay forever (cart spec: "a cleanup job comes with the deploy").
2. **Orphan charges wait.** The webhooks feature records payments Stripe took without an order (`UnmatchedPayments`). Someone has to give that money back.

This feature adds a **background job inside the API**: a .NET `BackgroundService` that wakes up on a timer and does both.

## Rules (each becomes a test)
1. **Guest carts** (`UserId` is null) whose `UpdatedAt` is more than **30 days** ago are deleted, with their items. A customer's cart is never deleted, however old.
2. **Unmatched payments** still open (`ResolvedAt` null) and at least **15 minutes** old:
   - if an order now has that `PaymentId`, the row is marked resolved, with no refund (checkout had simply not committed when the webhook came);
   - otherwise it's **refunded** through the payment gateway, and the row gets its `RefundId` and `ResolvedAt`.
3. Refunds are safe to repeat: the gateway's idempotency key is `refund:{paymentId}`. A job that crashes after refunding but before saving refunds again next time and gets the same refund back.
4. One payment failing to refund (Stripe down) doesn't stop the others. It stays open, is logged as an error, and is tried again next run.
5. Payments younger than 15 minutes are left alone, even if no order has them yet.
6. The job runs **once shortly after startup, then every N minutes** (`Jobs:IntervalMinutes`, default 15). `Jobs:Enabled=false` turns it off; tests do that, and call each step directly.
7. An exception in one run is logged and the next run happens as usual. Since .NET 6, an unhandled exception in a `BackgroundService` **stops the whole API** by default, so this is a real rule, not a nicety.
8. Shutting the API down stops the job promptly: the `CancellationToken` from the host reaches every query and HTTP call.
9. Never two runs at the same moment across instances: each run first takes an SQL Server application lock (`sp_getapplock`, session-owned, no wait). A run that can't get it skips its turn.

## Data
- No new tables.
- The cleanup's query uses the existing index on `Carts.UpdatedAt`.
- The refund query uses the filtered index on `UnmatchedPayments.CreatedAt` from the webhooks feature.

## API
No new endpoints.

Inside:
- `Jobs/MaintenanceJob.cs`: the `BackgroundService` loop, using `PeriodicTimer`.
- `Jobs/MaintenanceService.cs` (scoped): `DeleteOldGuestCartsAsync` and `ResolveUnmatchedPaymentsAsync`, each returning a count for the log.
- `Jobs/JobsOptions.cs`: the configuration.

## Screens
None. Refunded orphans are logged as warnings (decision 3).

## Out of scope
- A job scheduler library (Hangfire, Quartz), cron expressions, a jobs dashboard.
- Other cleanups: expired refresh tokens and old `StripeEvents` rows. They're one more method each and could follow the same pattern; not now.
- Emailing anyone about refunds.

## On Azure (for January)
- App Service F1 can't keep the app awake (`alwaysOn` is a paid feature). The app **sleeps after about 20 minutes without visitors**, and the job sleeps with it.
- So on Azure, carts are cleaned and orphans refunded the next time someone visits. For a demo store that's fine; a real store would use a paid plan or a timer-triggered Azure Function.
- The database pauses on its own when idle, and the job doesn't keep it awake while the app sleeps.

## Open questions (recommended answer first)
1. **Where the job runs.**
   - *Recommended:* **inside the API, as a `BackgroundService`.** It's the standard .NET answer to "how do you run scheduled work", needs no new Azure resource, and is cheap to test. On F1 it pauses while the app sleeps (above).
   - *Alternative:* a scheduled GitHub Actions workflow that calls a protected admin endpoint every 15 minutes. It runs even while nobody visits, but it wakes the app and the database every 15 minutes, which eats the free database allowance.
2. **Two copies of the API** (a scale-out, or the old and new versions overlapping during a deploy).
   - *Recommended:* **an SQL Server application lock** (`sp_getapplock`). A run that can't get the lock skips that turn. That's about 10 lines and a good interview answer to "what if there are two servers?"
   - *Alternative:* nothing for now. F1 is always one instance, and both steps are already safe to run twice (deletes are idempotent; refunds have idempotency keys), so the worst case is wasted work.
3. **Telling the admin about refunded orphans.**
   - *Recommended:* **log only** (a warning per refund, with the payment id). It's rare, the money goes back automatically, and the refund is visible in Stripe.
   - *Alternative:* an admin "Unmatched payments" list (API + screen).

## C#/.NET this teaches
- **`BackgroundService` and `IHostedService`:** how the host starts and stops them, and why a crash stops the app.
- **`PeriodicTimer`:** the modern timer for async loops, compared with `setInterval`.
- **Scopes outside a request:** a singleton can't take a scoped `DbContext`, so it uses `IServiceScopeFactory` and makes a scope per run.
- **Cancellation from the host** (`stoppingToken`), and why the loop catches `OperationCanceledException` only in that case.
- **Set-based deletes** with `ExecuteDeleteAsync`, and cascades to cart items.
- **Application locks in SQL Server** (`sp_getapplock`).
- **`TimeProvider`** in a job: "now" is injected, so tests decide what "30 days ago" means.

## Decisions
Answered by Oscar on 2026-12-12:
1. The job runs **inside the API** as a `BackgroundService`.
2. **An SQL Server application lock** keeps two copies from running at once (rule 9).
3. Refunded orphans are **logged only**; there's no admin screen.
