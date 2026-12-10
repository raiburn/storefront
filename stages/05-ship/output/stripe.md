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

## Open
- The manual test-mode check above.
- Webhooks: with the deploy, for disputes and for the rare card payment that stays `processing`, which is treated as declined for now.
- Exercise in lesson 09: card brand and last 4 on the order.
