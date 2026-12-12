# Spec: Stripe webhooks

Status: **approved 2026-12-11**.

## Goal
Today our API learns about a payment only while it's talking to Stripe: the charge at checkout and the refund on cancel. Anything that happens later, or outside our app, goes unnoticed:
- a refund made by hand in the Stripe dashboard;
- a customer disputing a charge with their bank (a chargeback);
- a refund that fails days later;
- a charge that went through after our API had given up on it, leaving money taken with no order.

With webhooks, Stripe **calls us** (`POST /api/stripe/webhook`) when these happen. The order and the admin screens then show the truth, so the store doesn't ship to a disputed charge or keep money it shouldn't.

## How Stripe webhooks behave (the rules are written for this)
- **Signed:** Stripe signs each call with the endpoint's secret (`whsec_…`). The `Stripe-Signature` header is an HMAC-SHA256 of the timestamp and the raw body. Anyone can POST to a public URL, so the signature is the only proof it's Stripe.
- **At least once:** a slow or failed answer (anything but 2xx) is retried for up to 3 days. The same event can arrive twice.
- **Any order:** `dispute.closed` can arrive before `dispute.created`.
- **Fast answer expected:** Stripe waits about 10 s.

## Rules (each becomes a test)
1. A call without a valid `Stripe-Signature` (missing, wrong secret, tampered body, or a timestamp older than 5 minutes) is a **400**, and nothing changes.
2. Each event is handled **once**. The event id (`evt_…`) is saved in the same transaction as its changes. A repeat gets a 200 and changes nothing, even if two copies arrive at the same moment (a unique key, not a check-then-insert).
3. Event types we don't handle get a 200 and are not saved: Stripe stops retrying, and we don't fill a table with noise.
4. If handling fails (the database is down), the answer is a 500 and nothing is saved. Stripe retries later.
5. **`charge.refunded`**, a refund made outside our app (see question 1):
   - for a `Paid` order, a full refund cancels it, releases its reservation and adds the event "Refunded in Stripe";
   - for a `Shipped` order, it records the refund and an event, and the status stays `Shipped`;
   - for an order we already cancelled and refunded ourselves, nothing changes (this is the echo of our own refund).
6. **`charge.dispute.created` / `updated` / `closed`** (see question 2):
   - the order stores the dispute's id and status (`needs_response`, `under_review`, `won`, `lost`…), and each change adds an event;
   - an event older than what's stored doesn't overwrite it (compared by the event's `created` time);
   - while a dispute is open, the order **can't be shipped** (409);
   - the admin list and the order page show it.
7. **`refund.failed`:** the order gets an event "Refund failed: {reason}" and an admin `Alert`, so someone refunds by another means.
8. **`payment_intent.succeeded` with no order**, an orphan charge (see question 3): if no order has that `PaymentId`, the payment is recorded as **unmatched**. If 15 minutes later there's still no order, it's refunded. The wait matters because the webhook can arrive before our checkout transaction commits.
9. The endpoint needs no sign-in (`[AllowAnonymous]`); the signature is its authentication. It is off (404) when `Payments:Provider` isn't `Stripe` or no webhook secret is set (see question 4).
10. A webhook for a payment we don't know at all (another app on the same Stripe account) is a 200 and is ignored.

## Data
- **New table `StripeEvents`:** `Id` (`evt_…`, primary key), `Type`, `ReceivedAt`. The primary key makes rule 2 safe under concurrency.
- **New table `UnmatchedPayments`:** `PaymentIntentId` (key), `Amount`, `Currency`, `CreatedAt`, `RefundId` (null until refunded), `ResolvedAt`.
- **`Orders`, two new nullable columns:** `DisputeId`, `DisputeStatus` (string). Existing rows get nulls.
- **`OrderEvent`:** no change. Webhook events have `ById = null` and a note that starts "Stripe: …".

## API
| Method | Path | |
| --- | --- | --- |
| POST | `/api/stripe/webhook` | Stripe's JSON event; 200 handled or ignored; 400 bad signature; 404 off; 500 retry |
| GET | `/api/admin/orders` | each row gains `disputeStatus` |
| GET | `/api/admin/orders/{number}` | gains `disputeId`, `disputeStatus`, `disputeUrl` (Stripe dashboard) |
| POST | `/api/admin/orders/{number}/ship` | 409 while a dispute is open |

Configuration: `Payments:Stripe:WebhookSecret` in user-secrets (and `Payments--Stripe--WebhookSecret` in Key Vault when we deploy).

## Screens (Stylhero)
- **Admin orders list:** a `Badge` "Disputed" (danger) next to the status.
- **Admin order page:**
  - an `Alert` (danger) "This charge is disputed ({status})", with a link to the dispute in Stripe;
  - the Ship button disabled, with the reason;
  - "Refund failed" shown as an `Alert` too.
- The customer sees nothing new apart from the events in their order's timeline ("Refunded by the store").

## Trying it locally (Oscar does the sign-in)
The Stripe CLI forwards test-mode events to `localhost`, so this needs no deploy:
1. `winget install Stripe.StripeCLI`, then `stripe login` (opens the browser; you approve it).
2. `stripe listen --forward-to localhost:5080/api/stripe/webhook` prints a `whsec_…` secret. Store it yourself with `dotnet user-secrets set "Payments:Stripe:WebhookSecret" "<whsec>" --project src/Storefront.Api`.
3. Refund an order in the Stripe dashboard, or use test card `4000 0000 0000 0259`, which always gets disputed, and watch the order change.

Automated tests don't need the CLI: they sign payloads with a test secret, exactly as Stripe does.

## Out of scope
- Answering disputes (uploading evidence) from our admin: you use Stripe's dashboard.
- Partial refunds as a feature (rule 5 only records them).
- Payouts, Connect, subscriptions.
- Retrying refunds automatically after `refund.failed`.
- Registering the production endpoint in Stripe: January, with the deploy. `setup.sh` gains a prompt for its secret then.

## Open questions (recommended answer first)
1. **A full refund made in the Stripe dashboard on a `Paid` order.**
   - *Recommended:* **cancel the order** and release its stock (rule 5). The money is gone, so shipping it would be giving goods away.
   - *Alternative:* only record an event and let an admin decide.
2. **Disputes.**
   - *Recommended:* **record them and block shipping while open** (rule 6). This is the usual chargeback-fraud pattern: pay with a stolen card, get the goods, the owner disputes.
   - *Alternative:* record only; shipping stays allowed.
3. **Orphan charges** (money taken, no order).
   - *Recommended:* **refund after 15 minutes** (rule 8). The 15-minute check runs in the background job we build next (the guest-cart cleanup feature), so this feature records them, and the job refunds them. Until the job exists, they show in the log.
   - *Alternative:* record them only, and refund by hand.
4. **No webhook secret configured.**
   - *Recommended:* **the endpoint is off (404) and the API still starts**, with a warning in the log. Local work doesn't need the Stripe CLI running.
   - *Alternative:* `Provider=Stripe` requires the secret at startup, like the API key.

## C#/.NET this teaches
- **Reading the raw request body** in ASP.NET Core: the signature covers the exact bytes, so model binding can't be used.
- **HMAC-SHA256 and constant-time comparison** (`CryptographicOperations.FixedTimeEquals`; Stripe.net has its own). We use Stripe.net's `EventUtility`, then read what it does and write the same in the tests to sign payloads.
- **Idempotent consumers:**
  - at-least-once delivery;
  - a primary key as the dedupe, and catching SQL Server's duplicate-key error (2627) through `DbUpdateException`;
  - events arriving out of order.
- **Authentication without a user:** `[AllowAnonymous]` plus a signature, and why it isn't a security hole.
- **Webhooks vs request/response:** what's "eventually consistent", and the race between a webhook and our own transaction (rule 8).
- **Structured logging** with `ILogger` message templates (`{EventId}`, `{Type}`), so a log search finds an event.

## Decisions
Answered by Oscar on 2026-12-11:
1. A full refund in the Stripe dashboard on a `Paid` order **cancels it** and releases its stock.
2. Disputes are **recorded and block shipping** while open.
3. Orphan charges are **refunded after 15 minutes** by the background job of the next feature; this feature records them.
4. Without a webhook secret the **endpoint is off (404)** and the API still starts, with a warning.
