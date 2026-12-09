# API: admin orders

Spec: `../01-spec/output/admin-orders.md`. Data: `../02-data/output/admin-orders.md`. Next stage: `04-web`.

## Endpoints as built
`Controllers/AdminOrdersController.cs`, `[Authorize(Roles = Admin)]` on the class. Logic in `Orders/OrderService.cs`.

| Method | Path | Result |
| --- | --- | --- |
| GET | `/api/admin/orders?status=&q=&page=&pageSize=` | `PagedResult<AdminOrderSummaryDto>`; 400 for an unknown status |
| GET | `/api/admin/orders/{number}` | `AdminOrderDto`; 404 |
| POST | `/api/admin/orders/{number}/ship` | body optional `{ carrier?, trackingNumber? }` → `AdminOrderDto`; 400 too long; 404; 409 |
| POST | `/api/admin/orders/{number}/cancel` | `{ reason }` (1–140) → `AdminOrderDto`; 400; 404; 409 |

Also changed:
- `OrderDto` gains `shippedAt`, `carrier`, `trackingNumber` (the customer sees tracking).
- `GET /api/inventory/movements` takes `reference=` (exact match, indexed), so the ledger can be filtered by order number (rule 12).

## Changes from the spec, and why
- **`AdminOrderDto` wraps `OrderDto`** (`{ order, customerEmail, warehouse, paymentId, refundId, canShip }`) instead of repeating its fields. The web page reuses the customer's order components on `order`.
- **An index on `StockMovements.Reference`** was added to the migration for the new ledger filter (conventions: every query gets its index).
- The customer's cancel and the store's cancel are now one private `CancelCoreAsync(number, ownerId, byId, note)`. The customer's behavior didn't change (its tests still pass).

## How shipping works
In one transaction, inside the execution strategy, for each line in line order:
1. `UPDATE InventoryLevels SET OnHand -= q, Reserved -= q WHERE … AND Reserved >= q AND OnHand >= q`. 0 rows = the reservation is gone → 409 naming the SKU, everything rolls back.
2. Read `OnHand` back (the row is locked by our UPDATE until commit) for the movement's `OnHandAfter`.
3. Add an `Issue` movement, `Reference` = order number, `CreatedBy` = the admin.

Then status, `ShippedAt`, carrier/tracking and the event, saved with the order's `RowVersion`: a customer cancelling at the same moment makes one of the two a 409 (rule 10). Lines are always processed in the same order, so two transactions can't deadlock on each other's rows.

## Tests
`AdminOrderTests`: 12 tests, every rule 1–12. The shared helpers from `OrderTests` moved to `OrderTestBase` so both classes use them. Whole suite: **148 pass** (133 before); 150 after the browser check added `PaymentGatewayTests`. The race test passed 5 runs in a row.

## Lesson notes
For `learn/07-admin-orders.md`: class-level `[Authorize(Roles)]` and 401 vs 403; composing `IQueryable` filters; `ExecuteUpdateAsync` with two `SetProperty`; reading inside a transaction after an UPDATE; `[FromBody(EmptyBodyBehavior = Allow)]`; nullable-enum query binding; refactoring two public methods onto one private core; composition in a record DTO.
