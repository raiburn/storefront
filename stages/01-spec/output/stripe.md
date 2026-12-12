# Spec: Stripe payments

Status: **approved 2026-12-09**.

## Goal
Checkout charges real cards through **Stripe** (test mode until launch) instead of the fake gateway, and **card numbers never reach our server**. The shopper types the card into Stripe's own field on our page (Stripe.js Payment Element). Our API only ever sees a token (`pm_…`) and Stripe's payment id (`pi_…`). Refunds on cancel go to Stripe. The fake gateway stays for tests and CI, chosen by configuration, so CI still needs no secrets.

## Why the card path changes
Today the checkout form posts the card number, expiry and CVC to `POST /api/orders`. With a real provider, that makes our API a system that handles card data: PCI DSS's longest questionnaire (SAQ D) and real liability. With Stripe.js the card goes from the browser straight to Stripe (SAQ A-EP territory). So `PaymentCard` leaves the API, and `PlaceOrderRequest.payment` becomes `{ paymentMethodId }`.

## Rules (each becomes a test)
1. `POST /api/orders` takes a **payment method id** (`pm_…`), never card fields. A request with card fields is a 400.
2. The gateway is chosen by configuration: `Payments:Provider` = `Fake` (default: tests, CI, local without keys) or `Stripe` (needs `Payments:Stripe:SecretKey`). Starting with `Stripe` and no key fails at startup with a clear message, not at the first order.
3. `GET /api/checkout/payment-config` tells the web app which provider is on and, for Stripe, the **publishable** key. The secret key is never sent.
4. Placing an order stays all or nothing, as today: reserve, save the order, charge, empty the cart, commit. Stripe is called with **our idempotency key**, so a retried request never charges twice, and a failure after the charge refunds it (the compensating refund from checkout).
5. A decline (`card_declined`, `insufficient_funds`, `expired_card`, `incorrect_cvc`…) is a 402 with Stripe's message for the shopper. Nothing is reserved or kept, the same as today.
6. **3-D Secure** (see question 2): if Stripe answers `requires_action`, nothing is kept, and the API returns 402 with `{ requiresAction: true, clientSecret }`. The page shows the bank's challenge (`stripe.handleNextAction`), then places the order again with the same payment intent. The second call confirms it and the order is made. If the shopper fails or cancels the challenge, nothing is charged.
7. The amount Stripe charges is the server's total, in cents (`decimal` × 100, no floating point), in the order's currency.
8. Cancelling a paid order (customer or store) refunds through Stripe. Refunding twice returns the same refund (Stripe idempotency key `refund:{paymentId}`).
9. The order keeps Stripe's payment id (`pi_…`) as `PaymentId`, and the admin order page links to it in the Stripe dashboard (test or live, from the key).
10. Stripe being down or timing out is a 503 "Payments are unavailable, try again", not a 500. Nothing is reserved or charged.
11. The fake gateway accepts the same payment method ids as Stripe's test mode (`pm_card_visa` approves, `pm_card_chargeDeclined` declines, `pm_card_chargeDeclinedInsufficientFunds`, `pm_card_authenticationRequired` asks for 3-D Secure), so the order tests read the same for both.

## Data
- No new tables. `Orders.PaymentId` and `RefundId` already exist and hold Stripe's ids.
- No migration.

## API
| Method | Path | |
| --- | --- | --- |
| GET | `/api/checkout/payment-config` | `{ provider: "fake" \| "stripe", publishableKey?, testMode }` |
| POST | `/api/orders` | body `{ address, payment: { paymentMethodId } \| { paymentIntentId }, expectedTotal }`; 402 declined, or `{ requiresAction, clientSecret, paymentIntentId }`; 503 Stripe unavailable |

Inside: `IPaymentGateway.ChargeAsync` takes a payment method id (or the intent id after 3-D Secure) instead of a card, and can answer approved, declined or "needs action". `StripePaymentGateway` uses the official `Stripe.net` package: a PaymentIntent created and confirmed in one call with our idempotency key; `Refund` with its own key.

## Screens (Stylhero)
- **Checkout**, Payment `Card`:
  - **Stripe:** Stripe's Payment Element (an iframe Stripe draws; we can't style it with Stylhero beyond Stripe's appearance options, set to match our tokens), with a "Test mode" `Badge` and the test card hint while the key is a test key.
  - **Fake:** a `Select` of test outcomes (Approved, Declined, Insufficient funds, Needs 3-D Secure) instead of card fields. Raw card fields leave the app entirely.
  - Placing the order: a `Button` with `loading`. For 3-D Secure, Stripe shows its modal, then we place the order again on our own.
- **Admin order**: the payment id links to the Stripe dashboard.

## Setup Oscar does himself
Creating the Stripe account and copying its **test** keys can't be done for him:
1. Sign up at stripe.com (free; test mode needs no business details).
2. Developers → API keys: copy the **publishable** (`pk_test_…`) and **secret** (`sk_test_…`) keys.
3. Run two `dotnet user-secrets set` commands (given in the PR), so the keys never enter the repo or the chat.

Until then, everything works on the fake provider, and the Stripe class is tested against **stripe-mock** (question 3).

## Out of scope
Webhooks (see question 4), saved cards and customers in Stripe, Apple/Google Pay buttons (the Payment Element may show them, but they're not tested), partial refunds, disputes, payouts, taxes through Stripe Tax, multiple currencies, and going live (live keys, business verification).

## Open questions (recommended answer first)
1. **How the card is collected.**
   - *Recommended:* **Payment Element on our checkout page + server-side confirm.** The page turns the card into a `pm_…` with Stripe.js. Our API creates and confirms the PaymentIntent inside today's all-or-nothing transaction. Same flow and same tests as today; only the token changes.
   - *Alternative:* **Stripe Checkout** (redirect to a Stripe-hosted page). The least PCI scope and almost no UI, but the order must be reserved *before* the redirect and finished by a webhook. That means pending orders, expiry, and a public webhook endpoint: a different design.
2. **3-D Secure (SCA).**
   - *Recommended:* **support it now** (rule 6). Many Mexican and European cards ask for it, test card `4000 0025 0000 3155` exercises it, and "what happens with SCA" is a common interview question.
   - *Alternative:* treat `requires_action` as a decline ("Use another card") for now.
3. **Testing the Stripe class.**
   - *Recommended:* **stripe-mock in Docker** (Stripe's official mock server, started by Testcontainers like SQL Server). It answers like the real API, so `StripePaymentGateway` is tested in CI with no keys and no network. Plus one manual end-to-end check in test mode once your keys are set.
   - *Alternative:* only unit tests with a mocked `HttpClient`, plus the manual check.
4. **Webhooks.**
   - *Recommended:* **not yet.** The synchronous confirm already tells us the result, and refunds are synchronous too. Webhooks come with the deploy, when there's a public URL (for disputes and reconciliation).
   - *Alternative:* add `POST /api/stripe/webhook` with signature checking now (tested with the Stripe CLI locally).

## C#/.NET this teaches
- Options validation at startup (`ValidateOnStart`, `IValidateOptions`) so a missing key fails fast.
- Choosing an implementation from configuration in DI (a factory or a `switch` in `Program.cs`).
- Calling a third-party SDK safely: idempotency keys, mapping its exceptions (`StripeException`) to our results, timeouts, and `HttpClient` lifetimes.
- Money as integer minor units at the boundary (`decimal` → `long` cents) and why.
- A discriminated result type: approved / declined / needs-action (a C# record hierarchy vs a TS union).
- Testcontainers with a second container (stripe-mock).
- Keeping card data off the server: what PCI scope means for the code.

## Decisions
Answered by Oscar on 2026-12-09:
1. **Payment Element on our page + server-side confirm** inside the existing all-or-nothing order transaction.
2. **3-D Secure supported now** (rule 6).
3. **stripe-mock in Docker** for the Stripe class in CI, plus one manual test-mode check with Oscar's keys.
4. **No webhooks yet**; they come with the deploy.
