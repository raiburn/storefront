# API: background jobs

Spec: `../01-spec/output/background-jobs.md`. Next stage: `05-ship` (no screens).

## What changed
- **`Jobs/JobsOptions.cs`:** `Jobs:Enabled` (true), `IntervalMinutes` (15), `StartupDelaySeconds` (10), `GuestCartDays` (30), `UnmatchedPaymentMinutes` (15). Checked at startup with `[Range]`.
- **`Jobs/MaintenanceService.cs`** (scoped):
  - `RunOnceAsync` opens the connection and takes `sp_getapplock` ('storefront-maintenance', Session, 0 ms timeout), runs both steps, then releases the lock in a `finally`. It returns `Ran: false` when another copy holds the lock.
  - `DeleteOldGuestCartsAsync` runs one `ExecuteDeleteAsync`.
  - `ResolveUnmatchedPaymentsAsync`: up to 50 per run, oldest first. Order found → resolved; otherwise refunded through `IPaymentGateway`. A failure is logged and stays open, and each row is saved on its own.
- **`Jobs/MaintenanceJob.cs`** (`BackgroundService`): startup delay, then `PeriodicTimer`. Each run gets a new DI scope and catches every exception except shutdown.
- **`Program.cs`:** options, `MaintenanceService`, `AddHostedService<MaintenanceJob>()`.
- **`tests/ApiFactory.cs`:** `Jobs:Enabled=false`.

## Changes from the spec
- `StartupDelaySeconds` is configurable, not fixed, so a test can start the timer immediately.
- Refunds are capped at 50 per run, so a backlog can't hold the lock for minutes. The rest wait for the next run.

## Tests
`BackgroundJobTests.cs`, 9 tests:
- old guest carts are deleted with their items;
- customers' carts are kept;
- orphans are refunded after 15 minutes;
- a matched payment isn't refunded;
- a payment younger than 15 minutes is left alone;
- one failure doesn't stop the rest;
- a repeat refund gets the same refund;
- the lock skips the run;
- the timer runs the job by itself after startup.

Total: **257 API tests pass**.

## Found while building
- **`SqlQuery(...).SingleAsync()` fails on a `DECLARE`/`EXEC` batch,** because EF wraps it as a subquery for `TOP 2`. Use `ToListAsync()` then `Single()`.
- Running locally against the dev database, the first run's SQL was: lock → `DELETE FROM [c]` → the unmatched query → release. The log shows EF's own migration lock (`__EFMigrationsLock`) is the same mechanism.

## Lesson notes
`learn/13-background-jobs.md`.
