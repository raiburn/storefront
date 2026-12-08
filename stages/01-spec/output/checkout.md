# Spec: Checkout and orders

Status: **approved 2026-12-08**.

## Goal
A shopper turns their cart into an order: they give a shipping address, pay, and get an order number. Stock for the order is reserved in the fulfillment almacén so it can't be sold twice. Afterwards the customer can see their order history and each order's detail, and cancel an order that hasn't shipped. Shipping orders from the admin side comes with the next feature (admin products and orders).

## Rules (each becomes a test)
1. Placing an order needs a signed-in customer (see question 2). A guest who clicks Checkout is sent to sign in, and their cart merges as it does today.
2. An empty cart, or a cart with any problem line (`unavailable`, `outOfStock`, `notEnoughStock`), can't be checked out: 409 naming the lines.
3. The client sends the total it showed the shopper. If the server's total differs (a price changed in between), it's a 409 with the new cart, and nothing is charged or reserved.
4. Placing an order is **all or nothing**, in one transaction: reserve stock for every line, create the order, charge the payment, empty the cart. If any step fails, nothing is kept.
5. Reserving raises `Reserved` on the fulfillment almacén's level for each variant; `OnHand` doesn't change until the order ships. Two shoppers racing for the last unit: one gets the order, the other a 409. (Built as one conditional `UPDATE … WHERE OnHand - Reserved >= quantity` per line, so SQL Server decides the race; see the API stage notes.)
6. A declined payment is a 402 with the gateway's reason; no order, no reservation, and the cart is untouched.
7. The same `Idempotency-Key` header sent twice (a double click, a retried request) returns the **same** order and charges once.
8. An order keeps a **snapshot** of what was bought: SKU, product and variant names, unit price, quantity, line total, and the address. Later changes to products or prices don't change past orders.
9. Totals are computed on the server in `decimal`: subtotal, shipping (see question 4), total. The web app shows them, never computes them.
10. Orders get a readable number (`SF-100001`, `SF-100002`…) from a SQL Server **sequence**, unique and never reused.
11. A customer sees only their own orders. Someone else's order id is a 404, not a 403, so ids can't be probed.
12. A customer can cancel an order while it's `Paid` (see question 3): the reservation is released, the payment is refunded, and the status becomes `Cancelled`. A shipped or cancelled order can't be cancelled (409).
13. Every status change is recorded with its time, so the order page can show a timeline.

## Data
- **`Order`**: Id (int), Number (`SF-…`, unique, from the sequence), UserId, Status (`Paid`, `Shipped`, `Cancelled`; stored as string), Subtotal, ShippingCost, Total (`decimal(10,2)`), Currency, shipping address fields (name, line 1, line 2, city, state, postal code, country, phone), PaymentId (the gateway's reference), IdempotencyKey (unique per user), PlacedAt, RowVersion.
- **`OrderLine`**: OrderId + line number as the key, VariantId (nullable: a deleted variant keeps the line), Sku, ProductName, VariantName, UnitPrice, Quantity, LineTotal. Check constraint Quantity ≥ 1.
- **`OrderEvent`**: OrderId, Status, At, Note. Insert-only, like the stock ledger.
- No existing data moves. `InventoryLevel.Reserved` already exists and starts being used.

## Payments
Behind an `IPaymentGateway` interface (`ChargeAsync`, `RefundAsync`), so the order code never knows which provider it talks to and tests swap in a fake. Which provider is question 1.

## API
| Method | Path | Auth | |
| --- | --- | --- | --- |
| GET | `/api/checkout/quote` | customer | the cart's subtotal, shipping and total, or the cart's problems |
| POST | `/api/orders` | customer | `Idempotency-Key` header; `{ address, payment, expectedTotal }` → 201 `OrderDto`; 400 bad address, 402 declined, 409 empty cart / problems / total changed / stock gone |
| GET | `/api/orders` | customer | the customer's orders, newest first, paged: number, date, status, item count, total |
| GET | `/api/orders/{number}` | customer | lines, address, totals, timeline; 404 if not theirs |
| POST | `/api/orders/{number}/cancel` | customer | → the order; 409 if not cancellable |

## Screens (Stylhero)
- **Cart page**: the Checkout `Button` is enabled when the cart has no problems, and goes to `/checkout` (or to sign in first, for a guest).
- **Checkout `/checkout`**: two `Card`s.
  - Shipping address: `TextField`s.
  - Payment: the fields question 1 decides.
  - A summary `Card` beside them (below on a phone): lines, subtotal, shipping, total, and a **Place order** `Button` with `loading`.
  - Errors show as an `Alert` above the button; a total change shows the new total and asks to confirm again.
- **Order placed `/orders/{number}`**: a success `Alert` with the number, then the same view as the order detail.
- **Order history `/orders`**: a `Table` (a list of `Card`s on a phone) with number, date, status `Badge`, items and total; `EmptyState` when there are none; `Pagination`.
- **Order detail**: lines, address, totals, a timeline of `OrderEvent`s, and a **Cancel order** `Button` that opens a confirm `Dialog` while the order is `Paid`.
- **AppBar user menu**: an "Orders" link.

## Out of scope
Admin order screens and marking orders shipped (next feature), emails, partial cancellations and returns, coupons, taxes broken out (see question 4), several addresses in an address book, guest checkout (see question 2), split shipments from several almacenes, and expiring unpaid orders.

## Open questions (recommended answer first)
1. **Payment provider.**
   - *Recommended:* a **fake gateway** behind `IPaymentGateway`, with test card numbers like Stripe's (`4242…` approves, `4000…0002` declines). There are no secrets or webhooks, CI stays self-contained, and the interface shows the design. Stripe can be plugged in later as one new class.
   - *Alternative:* **Stripe in test mode** now (Payment Element on the page, a PaymentIntent from the API, a webhook to confirm). It's more realistic, but you'd create a Stripe account and add its test keys as secrets, and the deploy has to expose a webhook.
2. **Guest checkout.**
   - *Recommended:* **sign in to check out.** Orders need an owner for the history and for cancelling, and the guest cart already merges on sign-in, so nothing is lost.
   - *Alternative:* guests check out with an email, and orders are looked up by number + email.
3. **When stock is reserved, and when it leaves.**
   - *Recommended:* **reserve when the order is placed** (payment is immediate, so a placed order is a paid one). Shipping (next feature) turns the reservation into an `Issue` movement in the ledger (`OnHand` and `Reserved` both drop). Cancelling releases it.
   - *Alternative:* take it off `OnHand` right away with an `Issue` movement and skip `Reserved`. That's simpler, but cancellations have to put stock back with a `Receipt`, and the ledger says stock left before it did.
4. **Shipping cost and taxes.**
   - *Recommended:* a **flat $5 shipping, free from $75**, set in configuration, and prices include tax (no tax line).
   - *Alternatives:* always free shipping, or a tax line (e.g. 16% IVA) on top of the prices.

## C#/.NET this teaches
- Transactions that span several tables, inside the retry strategy.
- Optimistic concurrency under real contention (`DbUpdateConcurrencyException`, retrying a reservation).
- Idempotency keys and a unique index that makes "do it once" true in the database.
- SQL Server sequences (`HasSequence`, `NextValueFor`) for order numbers.
- Owned types or complex types for the address (`ComplexProperty`).
- An interface with two implementations, picked with dependency injection (`IPaymentGateway`, the fake in tests).
- Enums as strings, and a tiny state machine for allowed status changes.
- `[FromHeader]` binding, 201 `CreatedAtAction` with a `Location` header, 402.
- Snapshots instead of foreign-key lookups for history.

## Decisions
Answered by Oscar on 2026-12-08:
1. **Fake payment gateway** behind `IPaymentGateway`, with Stripe-style test card numbers. Stripe later as one new class.
2. **Sign in to check out.** No guest checkout.
3. **Reserve when the order is placed**; shipping (next feature) turns it into an `Issue` movement; cancelling releases it.
4. **Flat $5 shipping, free from $75**, from configuration; prices include tax.
