# Web: Stripe payments

Spec: `../01-spec/output/stripe.md`. API: `../03-api/output/stripe.md`. Next stage: `05-ship`.

## Built
- **`web/src/orders/payment.tsx`**: a `PaymentDriver` interface with `collect()` (returns a `pm_…`) and `authenticate(clientSecret)`. Two forms provide one:
  - **Stripe**: `@stripe/stripe-js` 10.5.0 and `@stripe/react-stripe-js` 8.0.0.
    - `loadStripe` is cached per key.
    - `<Elements>` uses `mode: "payment"`, `paymentMethodCreation: "manual"` and cards only. Its appearance comes from the Stylhero tokens (read from the CSS variables, because the iframe can't see our CSS) and the Plus Jakarta Sans font.
    - `elements.submit()` and `createPaymentMethod` collect the card; `handleNextAction` runs 3-D Secure.
    - In test mode a hint lists the test cards. If Stripe.js can't load (blocked), the page says so.
  - **Test outcomes** (no Stripe keys): `ChoiceCard` radios in a `FieldSet` for Approved, Bank asks to confirm, Declined and Insufficient funds. 3-D Secure is a `Dialog` (Approve / Fail) whose buttons settle the promise `authenticate()` returned.
- **`CheckoutPage.tsx`**:
  - The card inputs and `parseExpiry` are gone. The page loads `/api/checkout/payment-config`, holds the driver in a ref, and places the order with `{ paymentMethodId }`.
  - On a 402 with `requiresAction`, it runs `authenticate`, then places again with `{ paymentIntentId }` and the **same** idempotency key.
  - A failed check shows the message and makes a new key.
- **Admin order page**: an "Open the payment in Stripe" `Link` (external) when the API sends `paymentUrl`.

## Browser check (local, fake provider)
1. Checkout shows the four test outcomes.
2. Chose "Bank asks to confirm" and placed the order. The bank dialog showed $129.00. **Fail** showed "Your bank couldn't confirm the payment. Nothing was charged.", and the database had nothing reserved and no new order.
3. Placed again and chose **Approve**: order SF-100055 was Paid, with 1 reserved.
4. Cancelled the test order: Cancelled, refund id recorded, stock released.

**Checked in real Stripe test mode** (2026-12-09; see the ship note). That check found that Stripe.js "endive" rejects `paymentMethodTypes`, so the form now uses `allowedPaymentMethodTypes`. `<Elements>` swallowed the error and showed the skeleton forever, so the `PaymentElement` now has an `onLoadError` that shows a message.

## Stylhero
No gaps found. `ChoiceCard`, `FieldSet`, `Dialog` and `Link external` covered it. A Stripe `appearance` preset in Stylhero would save every app from reading the CSS variables by hand.

## Checks
`npm run typecheck`, `npm test` (70, 68 before: −1 `parseExpiry`, +2 3-D Secure, +1 Stripe link), `npm run lint`, `npm run build`: pass.
