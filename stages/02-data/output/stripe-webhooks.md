# Data: Stripe webhooks

Spec: `../01-spec/output/stripe-webhooks.md`. Migration: `Data/Migrations/20261212075417_StripeWebhooks.cs`. Next stage: `03-api`.

## Tables and columns
- **`StripeEvents`** (`Data/Webhooks.cs`): `Id` (`evt_…`, nvarchar(100), primary key), `Type`, `ReceivedAt`. The primary key is what makes "handled once" safe when two copies arrive together: the second INSERT waits for the first transaction, then fails with error 2627.
- **`UnmatchedPayments`**: `PaymentIntentId` (key), `Amount` decimal(10,2), `Currency` nchar(3), `CreatedAt`, `RefundId`, `ResolvedAt`.
  - Filtered index on `CreatedAt` where `ResolvedAt IS NULL`: the background job's "open ones, oldest first".
  - `CK_UnmatchedPayments_Refund`: a refunded row is always resolved.
- **`Orders`**:
  - New columns: `DisputeId`, `DisputeStatus`, `DisputeUpdatedAt`, `RefundFailure`.
  - `CK_Orders_Dispute`: the three dispute columns are all set or all null.
  - New **unique filtered index on `PaymentId`** (`WHERE PaymentId IS NOT NULL`): every webhook finds its order by Stripe's payment id, and two orders can never share a charge.
- `Disputes.IsOpen` (`Data/Order.cs`): which of Stripe's dispute statuses still hold the goods (all but won, lost, warning_closed, prevented).

## Changes from the spec
- **`DisputeUpdatedAt`:** rule 6 compares an event's `created` time with what's stored, so that time is a column.
- **`RefundFailure`:** rule 7's admin `Alert` needs to know a refund failed without searching event notes.

## Old data
Nothing moves: all new columns are nullable and existing orders have no disputes. The unique index is safe because payment ids were always unique (a Stripe `pi_…` or the fake's `fake_ch_` + a GUID).

## Checks
- Applied to the local database; `has-pending-model-changes`: none.

## Lesson notes
- Filtered indexes twice: a unique index that ignores NULLs, and a "work queue" index holding only open rows.
- A primary key as a concurrency tool, not just an identity.
- Multi-column check constraints for "all or none".
