# Lesson 13: Background jobs

Code:
- `src/Storefront.Api/Jobs/MaintenanceJob.cs` (the timer)
- `src/Storefront.Api/Jobs/MaintenanceService.cs` (the work)
- `src/Storefront.Api/Jobs/JobsOptions.cs`

Tests: `tests/Storefront.Api.Tests/BackgroundJobTests.cs`. Spec: `stages/01-spec/output/background-jobs.md`.

Everything so far ran because a request came in. Two jobs don't have a request:
- deleting guest carts nobody touched for 30 days;
- refunding payments Stripe took with no order.

.NET's answer is a **hosted service**: an object the host starts with the app and stops with it.

## 1. `BackgroundService`
`MaintenanceJob.cs:10` inherits `BackgroundService` and overrides one method, `ExecuteAsync(CancellationToken stoppingToken)`. `Program.cs:47` registers it:

```csharp
builder.Services.AddHostedService<MaintenanceJob>();
```

What the host does with it:
- **Start:** it calls `StartAsync`, which starts `ExecuteAsync`, and doesn't wait for it to finish. The loop runs for the life of the app.
- **Shutdown** (Ctrl+C, a deploy, Azure recycling the app): it cancels `stoppingToken` and waits a few seconds for `ExecuteAsync` to return.

In Node you'd write `setInterval(run, 15 * 60_000)` next to `app.listen()` and hope. The difference is that .NET knows about the job: it starts it after configuration and DI are ready, and gives it a clean signal to stop.

## 2. `PeriodicTimer`
`MaintenanceJob.cs:26-31`:

```csharp
using var timer = new PeriodicTimer(TimeSpan.FromMinutes(settings.IntervalMinutes), clock);
do
{
    await RunAsync(stoppingToken);
}
while (await timer.WaitForNextTickAsync(stoppingToken));
```

`WaitForNextTickAsync` waits for the next tick and returns `true`. Unlike `setInterval`, **runs never overlap**: if one run takes longer than the interval, the next one starts when it ends instead of stacking up. Passing `clock` (a `TimeProvider`) means time is injected, as in the rest of the app.

The first run waits `StartupDelaySeconds` (line 24), so it doesn't compete with startup.

## 3. Scopes outside a request
`MaintenanceJob` is a **singleton**: there's one for the life of the app. `StoreDbContext` is **scoped**: one per request, then disposed. A singleton can't take a scoped service in its constructor. The DI container refuses, because that one `DbContext` would live forever and pile up tracked entities.

So the job does what ASP.NET Core does per request: it makes a scope per run (line 47):

```csharp
await using var scope = scopes.CreateAsyncScope();
var result = await scope.ServiceProvider.GetRequiredService<MaintenanceService>().RunOnceAsync(ct);
```

Everything resolved inside (the service, its `DbContext`, the payment gateway) is fresh for this run and disposed at the end of the `using`. In TS terms, it's like creating a new Prisma transaction or request context per tick, not sharing one module-level object.

## 4. One crash mustn't stop the shop
Since .NET 6, an exception escaping `ExecuteAsync` **stops the whole app** (`BackgroundServiceExceptionBehavior.StopHost`). The host's view is that it's safer to stop than to keep running without a job you counted on. For us, a database hiccup would take the store offline.

So `RunAsync` catches it (`MaintenanceJob.cs:52`):

```csharp
catch (Exception e) when (!ct.IsCancellationRequested)
```

That catches everything except "we're shutting down". Line 33 catches `OperationCanceledException` *only when* `stoppingToken` asked for it, because that's a normal stop, not an error. The `when` filter decides before the `catch` runs; TS has no equivalent, so you'd write `if` inside the `catch` and rethrow.

## 5. Set-based delete
`MaintenanceService.cs:72`:

```csharp
await db.Carts.Where(c => c.UserId == null && c.UpdatedAt < cutoff).ExecuteDeleteAsync(ct);
```

This is one `DELETE … WHERE` in SQL. No carts are loaded into memory, however many there are. Their items go too, because the foreign key was created with `ON DELETE CASCADE` (cart migration). `ExecuteDeleteAsync` doesn't run EF's own cascade (it never loads anything), so the database's cascade is what matters here.

## 6. Two copies of the API: an application lock
During a deploy, or with more than one server, two copies of the app run at once, each with its own timer. `RunOnceAsync` (line 31 onwards) takes an **SQL Server application lock** first:
- `sp_getapplock @Resource = 'storefront-maintenance', @LockOwner = 'Session', @LockTimeout = 0`
- **A named lock that isn't on any table.** Every copy asks for the same name, and only one gets it.
- **`@LockTimeout = 0`:** don't wait. If someone else has it, skip this turn; they're doing the work.
- **`@LockOwner = 'Session'`:** the lock belongs to the *connection*, so the code opens the connection itself (`OpenConnectionAsync`, line 31). EF then keeps using that one connection for every query until `CloseConnectionAsync`. Without that, EF opens and closes a connection per query, and the lock would be released after the first one.
- `sp_releaseapplock` runs in a `finally` (line 43).

EF Core does exactly this itself. Look at the log when the API starts: `sp_getapplock @Resource = '__EFMigrationsLock'` keeps two copies from migrating at once.

The test `A_run_skips_its_turn_while_another_copy_holds_the_lock` opens its own `SqlConnection`, takes the lock, and checks that the job skips.

## 7. `SqlQuery` and composition
The lock's result is read with `db.Database.SqlQuery<int>(…)`. The first version ended with `.SingleAsync()` and every test failed:

> 'FromSql' or 'SqlQuery' was called with non-composable SQL and with a query composing over it.

`Single` makes EF wrap your SQL as a subquery (`SELECT TOP 2 … FROM (your SQL)`), so it can check there's exactly one row. A batch with `DECLARE` and `EXEC` can't be a subquery. The fix (line 64) is `ToListAsync()`, which sends the SQL as written, and then `.Single()` on the list, in memory. The rule: **raw SQL that isn't a plain SELECT, materialize first**.

## 8. Refunds that are safe to repeat
`ResolveUnmatchedPaymentsAsync`:
- **A failed refund doesn't stop the rest** (line 111). It stays open and is tried next run.
- **Each row is saved right after its refund** (line 118), so a crash loses at most one row's save.
- **Refunding that row again is harmless,** because the gateway sends Stripe the idempotency key `refund:{paymentId}`, and Stripe returns the same refund. The test `Refunding_again_after_a_crash_gets_the_same_refund` re-opens a row by hand and checks that the refund id doesn't change.

That's the pattern for any job that calls the outside world: **make each step idempotent, then retrying is always safe**.

## 9. Validating options with attributes
`JobsOptions.cs:16` uses `[Range(1, 1440)]`, and `Program.cs:45` adds `.ValidateDataAnnotations().ValidateOnStart()`. `JwtOptions` already does the same. For "each value in a range", attributes are enough; `PaymentsOptions` needed a hand-written `IValidateOptions` because its rules involve two values at once (keys from the same mode).

## On Azure
App Service F1 sleeps after about 20 minutes without visitors (`alwaysOn` is a paid feature), and the job sleeps with it. Carts are cleaned and orphans refunded on the next visit. For always-on scheduled work you'd use a paid plan or a timer-triggered Azure Function.

## Exercise
Expired refresh tokens pile up too. Add a third step, `DeleteExpiredRefreshTokensAsync`:
- delete `RefreshTokens` whose `ExpiresAt` is more than 7 days ago, in one `ExecuteDeleteAsync`;
- call it from `RunOnceAsync` and add its count to `MaintenanceResult`;
- write the test: insert one expired 8 days ago and one that expired yesterday, run, and check that only the first is gone.

Check `Data/Identity.cs` for the entity's field names first. Why keep them 7 days after expiry instead of deleting them the moment they expire? Hint: look at how token reuse is detected in lesson 03.
