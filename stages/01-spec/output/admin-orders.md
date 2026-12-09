# Spec: Admin orders

Status: **approved 2026-12-09**.

## Goal
An admin sees every customer's orders in one place, finds one by number, customer email or status, and opens it. They can **mark a paid order shipped**: its reservation in the almacén turns into an `Issue` movement in the stock ledger, so `OnHand` and `Reserved` both drop and the ledger shows the stock leaving because of that order. The customer then sees the order as shipped, with the tracking number if one was given. (Admin products and variants are the next feature; see question 1.)

## Rules (each becomes a test)
1. Every `/api/admin/orders` endpoint needs the `Admin` role: signed out is 401, a customer is 403.
2. The admin list shows all customers' orders, newest first, paged, with number, date, customer email, status, item count and total.
3. The list filters by status (`Paid`, `Shipped`, `Cancelled`) and by a search text that matches the order number or the customer's email (contains, case-insensitive). Filters combine.
4. The admin detail is the customer's order view plus the customer's email, the almacén code, the payment and refund ids, and what the admin can do next (`canShip`, `canCancel`).
5. Only a `Paid` order can be shipped. Shipping a shipped or cancelled order is a 409, and nothing changes.
6. Shipping is **all or nothing**, in one transaction: for every line, one conditional `UPDATE` lowers both `OnHand` and `Reserved` by the quantity (only where `Reserved >= quantity`), and one `Issue` movement is written with `Reference` = the order number, the admin as `CreatedBy`, and the right `OnHandAfter`. Then the status becomes `Shipped` with an event.
7. If a level no longer holds the reservation (it was changed by hand), shipping is a 409 naming the SKU, and nothing is kept.
8. A line whose variant was deleted (`VariantId` null) is shipped without a movement; the event note says so.
9. Shipping takes an optional carrier and tracking number (see question 3). Both are stored on the order and shown to the customer.
10. A customer cancelling and an admin shipping the same order at the same moment: exactly one wins (the order's `RowVersion`), the other gets a 409, and stock ends consistent (either released or issued, never both).
11. An admin can cancel a `Paid` order on the customer's behalf (see question 2), with a required reason: same effect as the customer's cancel (release, refund), and the event note says it was the store and why.
12. The admin inventory ledger shows the order's movements, and filtering it by reference `SF-…` finds them.

## Data
- **`Order`**: add `ShippedAt` (nullable), `Carrier` (nullable, ≤ 50), `TrackingNumber` (nullable, ≤ 100). No existing rows change; old orders get nulls.
- **`OrderEvent`**: add `ById` (nullable, the admin who made the change; null for the customer's own actions).
- Index on `Orders (Status, PlacedAt)` for the filtered admin list.
- No new tables. `StockMovement` already has `Reference` and `CreatedById`.

## API
| Method | Path | Auth | |
| --- | --- | --- | --- |
| GET | `/api/admin/orders?status=&q=&page=&pageSize=` | admin | paged `AdminOrderSummaryDto` |
| GET | `/api/admin/orders/{number}` | admin | `AdminOrderDto`; 404 |
| POST | `/api/admin/orders/{number}/ship` | admin | `{ carrier?, trackingNumber? }` → the order; 400 too long; 404; 409 not shippable / reservation missing / changed at the same moment |
| POST | `/api/admin/orders/{number}/cancel` | admin | `{ reason }` → the order; 400 no reason; 404; 409 not cancellable |

The customer's `OrderDto` gains `shippedAt`, `carrier` and `trackingNumber`.

## Screens (Stylhero)
- **Admin orders `/admin/orders`**: status `Select` + search `TextField` above a `Table` (number links to the detail, date, customer, status `Badge`, items, total), `Pagination`, `EmptyState` when nothing matches. Filters live in the URL query so the page can be linked and the back button works.
- **Admin order `/admin/orders/:number`**: the same layout as the customer's order detail (lines, address, totals, timeline) plus a customer/payment `Card`, and two actions while `Paid`:
  - **Mark shipped** `Button` → `Dialog` with optional carrier and tracking `TextField`s.
  - **Cancel order** `Button` (danger) → `Dialog` with a required reason `TextField`.
  - Errors in an `Alert`; success in a `Toast`.
- **Customer order detail**: when shipped, shows carrier and tracking number.
- **AppBar admin menu**: "Admin: orders".

## Out of scope
Partial shipments and splitting an order across almacenes, a `Delivered` status (see question 4), returns and refunds after shipping, carrier integrations and label printing, emails, editing an order's address or lines, bulk actions, and admin products/variants (next feature).

## Open questions (recommended answer first)
1. **One feature or two.**
   - *Recommended:* **admin orders now, admin products and variants as the next PR.** Each stays small enough to review and teach; orders finishes the stock story checkout started.
   - *Alternative:* one "admin panel" PR with both.
2. **Can the store cancel an order?**
   - *Recommended:* **yes, while `Paid`, with a required reason** (out of stock found at packing, fraud, customer called). It reuses the customer cancel code.
   - *Alternative:* only customers cancel; the admin can only ship.
3. **Tracking info when shipping.**
   - *Recommended:* **optional carrier and tracking number**, free text, shown to the customer. No carrier list or links.
   - *Alternatives:* none at all (just a status), or required tracking.
4. **A `Delivered` status.**
   - *Recommended:* **no, stop at `Shipped`.** Without a carrier integration nobody would know when to set it.
   - *Alternative:* an admin "Mark delivered" button.

## C#/.NET this teaches
- Role-based authorization on a whole controller (`[Authorize(Roles = "Admin")]`) and testing 401 vs 403.
- `ExecuteUpdateAsync` touching two columns at once, and `OUTPUT`-style reading of the new value (or a re-read in the transaction) to fill `OnHandAfter`.
- Composing `IQueryable` filters step by step (`if (status is not null) query = query.Where(...)`), and why it still runs as one SQL query.
- Reusing one private method from two public ones (customer and admin cancel) with a parameter object instead of copy-paste.
- An EF migration that adds nullable columns and an index: what SQL it writes and why it's safe on a live table.
- Optimistic concurrency between two different actors (customer cancel vs admin ship).

## Decisions
Answered by Oscar on 2026-12-09:
1. **Two PRs**: admin orders now, admin products and variants next.
2. **The store can cancel** a `Paid` order, with a required reason.
3. **Optional carrier and tracking number**, free text, shown to the customer.
4. **No `Delivered` status**; orders stop at `Shipped`.
