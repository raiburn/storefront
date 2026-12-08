# Data: checkout and orders

Spec: `../01-spec/output/checkout.md` (approved 2026-12-08). Next stage: `03-api`.

## Added
New file `Data/Order.cs`, migration `*_Orders.cs`:
- **Sequence `OrderNumbers`**, starting at 100001. `Orders.Number` defaults to `CONCAT('SF-', NEXT VALUE FOR OrderNumbers)`, so SQL Server numbers each order on insert and EF reads it back (rule 10). A sequence never hands out a number twice, even when an insert rolls back, so numbers can have gaps but no repeats.
- **`Orders`**:
  - `UserId` → AspNetUsers and `WarehouseId` → Warehouses (the almacén holding the reservation), both `Restrict`: orders are history.
  - `Status` stored as text, the money columns as `decimal(10,2)`, `Currency` as `char(3)`, `PaymentId`, `RefundId`, `PlacedAt`, `RowVersion`.
  - The address is an EF **complex type** (`ComplexProperty`): eight `Address_*` columns in `Orders`, not a table of its own.
  - A unique index on **(UserId, IdempotencyKey)** makes rule 7 true in the database.
  - A check constraint `Total = Subtotal + ShippingCost`.
- **`OrderLines`**: key **(OrderId, LineNumber)**, a snapshot of SKU, names and price (rule 8). `VariantId` is nullable with `SET NULL` on delete, so deleting a variant keeps the line. Check constraints: `Quantity >= 1`, `LineTotal = UnitPrice * Quantity`.
- **`OrderEvents`**: insert-only timeline (rule 13), cascades with the order.

No existing data moves. `InventoryLevel.Reserved` (from the almacén feature) starts being used in the API stage.

## Housekeeping
A broken character in a `StoreDbContext.cs` comment (`…` saved in the wrong encoding) is fixed.

## Checks
- `dotnet build -warnaserror`: pass.
- 6 new tests in `OrderDataTests`, all rolled back:
  - numbers come from the sequence, one after another;
  - one order per (customer, key);
  - the total and line-total check constraints;
  - a deleted variant keeps the order line;
  - the address lives in `Orders`.
- No pending model changes.

## Lesson notes
`learn/06-checkout.md` part 1: sequences with `HasDefaultValueSql`, complex types, `SET NULL` for history, and check constraints that do arithmetic.
