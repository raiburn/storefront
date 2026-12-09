# Web: admin orders

Spec: `../01-spec/output/admin-orders.md`. API: `../03-api/output/admin-orders.md`. Next stage: `05-ship`.

## Screens built
- **`/admin/orders`** (`web/src/admin/OrdersPage.tsx`, `AdminOrdersPage`):
  - status `Select` and a search `Input` (number or customer email), then a `Table` with number link, date, customer, status `Badge`, items and total.
  - `Pagination`, `Skeleton` while loading, `Alert` on error, and an `EmptyState` that tells "no orders yet" apart from "no orders match".
  - Filters live in the URL (`?status=paid&q=ana&page=2`). Typing waits 300 ms before it changes the URL and calls the API.
- **`/admin/orders/:number`** (`AdminOrderPage`):
  - the customer's order layout, plus a **Store** `Card` (customer, almacén, payment id, refund id);
  - **Mark shipped** opens a `Dialog` with optional carrier and tracking `Input`s;
  - **Cancel order** (danger) opens a `Dialog` with a required reason. An empty reason shows a field error without calling the API.
  - Success shows a `Toast`; API errors show an `Alert` in the dialog.
- **Customer order page**: a **Shipment** `Card` (date, carrier, tracking number) once the order ships.
- **AppBar menu**: "Admin: orders".

The order layout (items, totals, address, shipment, timeline) moved out of `OrderPage` into `OrderDetails` in `orders/OrderPages.tsx`. The customer's page and the admin's both use it, each passing its own buttons in `side`.

## Stylhero
Components: Table, Badge, Select, Input, Pagination, EmptyState, Skeleton, Alert, Card, Dialog, Button, Toast, Timeline, Link, Stack, Text.

Gaps found:
- **`Button` has no icon slot** (`start`/`icon`); icons go in as children, and the spacing comes from the button's gap.
- **A key/value row** (`SummaryRow`) is now used in three cards. A Stylhero `DescriptionList` would fit, with wrapping for long values built in.

## Browser check (real API, local, admin signed in by Oscar)
1. The list showed 3 orders, newest first. The Cancelled filter left 1, and searching `100051` left 1; both changed the URL.
2. Shipped SF-100051 with DHL and a tracking number. The toast read "1 item left MAIN". The database showed tote stock MAIN 9 → 8 on hand and 3 → 2 reserved, one `Issue −1` movement with reference SF-100051 by the admin, and the event `ById` set.
3. Cancelling SF-100052 with no reason showed the field error. With "Damaged at packing" the first try failed with a 500 (see below). After the fix it worked: reserved 2 → 0, refund id shown, the timeline note gave the store's reason, and the event was by the admin.

Fixed after looking:
- **Bug from the checkout feature:** `FakePaymentGateway` kept charges only in memory, so after any API restart, refunding an older order threw "No charge …" and became a 500. Cancelling the customer's own order had the same problem. The transaction rolled back (still Paid, still reserved), so no data went wrong. The fake now refunds any `fake_ch_` id, like a real provider that remembers its charges. Two new tests in `PaymentGatewayTests`.
- A long customer email wrapped under its label in the Store card. `SummaryRow` now keeps long values right-aligned and wraps them on their own side.

Not checked in the browser:
- **Phone width:** Chrome won't resize here.
- **The customer's view of a shipped order:** the test customer's password was never saved. A Vitest test and an API test cover it.

## Checks
`npm run typecheck`, `npm test` (57, 9 new in `admin/orders.test.tsx`), `npm run lint`, `npm run build`: pass.
