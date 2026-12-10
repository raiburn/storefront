# Ship: Stripe payments

- PR: https://github.com/raiburn/storefront/pull/8 (branch `feature/stripe`).
- CI: **green** on the first run (`api` 1m34s, including stripe-mock in Docker; `web` 27s).
- Lesson: `learn/09-stripe.md`, linked from `learn/README.md`.
- README: feature text, secrets block (optional Stripe keys), API table, roadmap. `references/aws.md`: Stripe keys in the Secrets Manager secret.

## Lambda check
- The Stripe client goes through `IHttpClientFactory`.
- Keys come from configuration (user-secrets locally, Secrets Manager on AWS).
- No disk, no background work.
- The fake gateway keeps state in memory as before. It's only for tests and local work.

## Manual check with real Stripe test mode (Oscar's keys)
1. Create a free Stripe account. In test mode, go to Developers → API keys.
2. Set the three user-secrets from the README (`Payments:Provider`, `SecretKey`, `PublishableKey`) and restart the API.
3. At checkout, Stripe's card field should show with the test-mode hint.
   - `4242 4242 4242 4242`: the order is paid. The admin order page has an "Open the payment in Stripe" link, and the payment shows as succeeded in Stripe's dashboard.
   - `4000 0027 6000 3184`: Stripe's 3-D Secure test page opens. **Complete** pays the order; **Fail** shows the message and keeps nothing.
   - `4000 0000 0000 0002`: "Your card was declined."
4. Cancel the paid order: the refund shows in Stripe.

### Result: 2026-12-09, all passed (after three fixes)
- `4242`: SF-100058 paid. The admin link opened the payment in the dashboard (USD 129.00, succeeded, `metadata.customer` set).
- `4000 0027 6000 3184`: Stripe's 3DS2 test page opened. **Fail** showed Stripe's message and created no order. Retried and **Complete**: SF-100061 paid.
- `4000 0000 0000 0002`: "Your card was declined." No order was created, and stock is unchanged (7 left after the two paid orders).
- SF-100058 cancelled: refund `re_…` recorded on the order, and the payment shows as refunded in Stripe.
- No orders came from the failed attempts. Order numbers have gaps (the SQL sequence isn't rolled back), which is expected.

Fixes it took (all API-version drift that stripe-mock couldn't see):
1. Stripe.js "endive" rejects `paymentMethodTypes`, so the form uses `allowedPaymentMethodTypes`. `onLoadError` now shows a message instead of an endless skeleton.
2. Real Stripe refuses `automatic_payment_methods` next to `confirmation_method=manual`.
3. Without it, Stripe wanted a `return_url` for redirect methods. We now send `AllowedPaymentMethodTypes = ["card"]`.

## Open
- Webhooks: with the deploy, for disputes and for the rare card payment that stays `processing`, which is treated as declined for now.
- Exercise in lesson 09: card brand and last 4 on the order.
