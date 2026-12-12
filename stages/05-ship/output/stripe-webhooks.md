# Ship: Stripe webhooks

Spec `../../01-spec/output/stripe-webhooks.md` → data → API → web. Lesson: `learn/12-stripe-webhooks.md`.

## Checks
- `dotnet build -warnaserror`: clean. `dotnet test`: 248 passed.
- Web: 74 passed; `tsc -b`, `oxlint` and `vite build` are clean.
- The migration applied to the local database; `has-pending-model-changes` reports none.

## Manual check with real Stripe (Oscar, when convenient)
This needs the Stripe CLI and his sign-in:
1. `winget install Stripe.StripeCLI`, then `stripe login`.
2. `stripe listen --forward-to localhost:5080/api/stripe/webhook`. Store the printed `whsec_…` with `dotnet user-secrets set "Payments:Stripe:WebhookSecret" "<whsec>" --project src/Storefront.Api`, then restart the API.
3. Place an order and refund it in the Stripe dashboard: the order should turn Cancelled, and its stock should be released.
4. Place an order with card `4000 0000 0000 0259`: the admin page should show the dispute alert, with no Ship or Cancel.

## Open
- **The production webhook endpoint** is registered in Stripe's dashboard with the Azure deploy (January). `setup.sh` gains a prompt for its secret, stored as `Payments--Stripe--WebhookSecret` in Key Vault.
- **Refunding unmatched payments** after 15 minutes: done by the background job (`stages/03-api/output/background-jobs.md`).
- Exercise in lesson 12: log `payment_intent.payment_failed`.
