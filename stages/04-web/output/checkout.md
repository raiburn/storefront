# Web: checkout and orders

Inputs: `../01-spec/output/checkout.md`, `../03-api/output/checkout.md`. Next stage: `05-ship`.

## Screens built
- **Cart page**:
  - **Checkout** is a link to `/checkout` when no line has a problem, and a disabled button described by "Fix the items above to check out" when one does.
  - Guests see "You'll sign in or create an account before paying. Your cart comes with you."
- **`/checkout`** (signed in; a guest goes to sign in and comes back, and the cart merges):
  - **Shipping address:** `Input`s with `autocomplete` hints.
  - **Payment:** card number, expiry (MM/YY) and CVC, with an info `Alert` listing the test cards.
  - **Order summary:** lines, subtotal, shipping ("Free", or $5 with a "Free shipping from $75" hint), total, "Prices include tax", and **Place order · $X**.
  - **Errors:** form errors are checked before sending, and server field errors are mapped back to their fields. Declines and conflicts show in an `Alert`; on a 409 the totals reload.
- **`/orders/{number}`**:
  - a success `Alert` right after placing, and a status `Badge`;
  - an items card with totals, a "Shipping to" card and a "History" `Timeline`;
  - **Cancel order** opens a confirm `Dialog`, then a toast confirms the refund.
- **`/orders`**: a `Table` of orders with status `Badge`s and `Pagination`, and an `EmptyState` when there are none.
- **User menu**: "Orders" for every signed-in user.

## Code
- `web/src/orders/api.ts`: types mirroring `OrderDtos.cs`, `ordersApi` (sends the `Idempotency-Key`), `parseExpiry`, `formatDate` / `formatDateTime` (en-US like prices), and status labels and tones.
- `web/src/orders/CheckoutPage.tsx`, `OrderPages.tsx` (list, detail, cancel dialog), `SummaryRow.tsx`.
- `App.tsx`: `RequireSignedIn` guard and the three routes.
- `test/render.tsx`: recorded calls now include the idempotency key.

## Browser check (real API, local)
I checked this flow as a local test customer created for it:
1. As a guest, I added 2 shirts and clicked Checkout. That sent me to sign in.
2. After signing in, I landed back on checkout with the 2 shirts, and $98 showed free shipping.
3. The decline card showed "Your card was declined." The cart stayed.
4. The 4242 card placed SF-100002. The badge cleared, and the database showed Reserved 2 with OnHand 20 unchanged.
5. Cancelling through the dialog showed the toast and the timeline. The database showed Reserved 0, status Cancelled and a refund id.

SF-100001 was used by the declined attempt, which rolled back; the sequence skipped it, as designed.

Fixed after looking:
- The form and summary were squeezed into narrow grid columns. Both pages now use a two-column flex layout that wraps on small screens.
- Dates showed in the browser's Spanish locale on an English page. They're now fixed to en-US, like prices.
- The order-number cell had header shading.
- The cart said "taxes are calculated at checkout". It now says prices include tax.

Not checked in the browser: phone width (Chrome won't resize the window here).

## Checks
- `npx tsc -b`, `npx oxlint`: clean. `npm run build`: pass.
- `npx vitest run`: 48 pass, 11 of them new in `orders.test.tsx`:
  - `parseExpiry`;
  - a guest sent to sign in;
  - totals and the shipping hint;
  - local validation;
  - placing an order (body, key and cart reload);
  - a decline that makes a new key;
  - a 409 that reloads totals;
  - the cart's checkout link;
  - the orders list and its empty state;
  - cancelling through the dialog.
