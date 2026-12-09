# Data: admin orders

Spec: `../01-spec/output/admin-orders.md` (approved 2026-12-09). Next stage: `03-api`.

## Changed
Migration `*_AdminOrders.cs`, entities in `Data/Order.cs`:
- **`Orders`**: `ShippedAt` (nullable `datetime2`), `Carrier` (nullable, ≤ 50), `TrackingNumber` (nullable, ≤ 100).
  - Index **(Status, PlacedAt)** for the admin list ("all paid orders, newest first").
  - Check constraint **`CK_Orders_ShippedAt`**: a `Shipped` order has a `ShippedAt`, and no other order does.
- **`OrderEvents`**: `ById` (nullable) → AspNetUsers, `Restrict`. The admin who shipped or cancelled; null when the customer acted.

## Old data
Nothing moves: every new column is nullable, so existing rows get `NULL`. The check constraint is added after the columns and every existing order is `Paid` or `Cancelled` with no `ShippedAt`, so it passes on a live table.

## Seed
Unchanged. A fresh database has no orders; tests create their own.

## Checks
- `dotnet build -warnaserror`: pass.
- `OrderDataTests`: 9 pass (3 new: the ShippedAt constraint both ways; carrier, tracking and event author round-trip).
- No pending model changes.

## Lesson notes
`learn/07-admin-orders.md` part 1: adding nullable columns safely, a check constraint that ties two columns together, and `Restrict` for "who did it" foreign keys.
