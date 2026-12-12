# Lesson 12: Stripe webhooks

Code:
- `src/Storefront.Api/Controllers/StripeWebhookController.cs`
- `src/Storefront.Api/Payments/StripeWebhookService.cs`
- `src/Storefront.Api/Data/Webhooks.cs`

Tests: `tests/Storefront.Api.Tests/StripeWebhookTests.cs`. Spec: `stages/01-spec/output/stripe-webhooks.md`.

Until now our API only learned about payments while it was talking to Stripe. A webhook turns that around: Stripe sends an HTTP POST to us when something happens, such as a refund made in the dashboard, a chargeback, a refund that failed, or a payment that succeeded late. This lesson is about receiving those calls safely.

## 1. Reading the raw body
`StripeWebhookController.cs:34`:

```csharp
using var reader = new StreamReader(Request.Body);
var json = await reader.ReadToEndAsync(ct);
```

Every other controller takes a typed parameter (`PlaceOrderRequest req`) and lets ASP.NET Core bind the JSON into it. Here we can't. The signature covers the **exact bytes** Stripe sent, and binding then re-serializing would change spacing and key order. So the action has no body parameter and reads `Request.Body` as text.

In Express it's the same trap: `express.json()` replaces the body with an object, and Stripe's docs tell you to use `express.raw({ type: "application/json" })` on the webhook route.

## 2. The signature: HMAC-SHA256
Stripe sends `Stripe-Signature: t=1765500000,v1=5257a8…`:
- `t` is the time it signed.
- `v1` is `HMAC-SHA256(key: whsec_…, message: "{t}.{body}")` in hex.

Only Stripe and we know the `whsec_` secret, so only Stripe can produce a matching `v1`.

`EventUtility.ConstructEvent` (line 41) recomputes the HMAC and compares it. Read the test helper at `StripeWebhookTests.cs:406` to see the whole algorithm in four lines:

```csharp
var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{json}"));
return $"t={t},v1={Convert.ToHexStringLower(mac)}";
```

Two details matter for security:
- **The timestamp is inside what's signed,** and anything older than 5 minutes is refused (`ToleranceSeconds`). Someone who captures a real request can't replay it tomorrow.
- **The comparison runs in constant time.** A normal `==` on strings stops at the first different character, so the response time leaks how many characters were right. A constant-time compare always looks at every byte: .NET's own is `CryptographicOperations.FixedTimeEquals`, and Stripe.net uses its own helper for this (`SecureEquals`) inside `ConstructEvent`. That's one reason to use the SDK rather than writing the check ourselves.

TS: Node's `crypto.createHmac("sha256", secret).update(`${t}.${body}`).digest("hex")` and `crypto.timingSafeEqual`.

## 3. `[AllowAnonymous]` isn't a hole
Line 16. No user signs in to call this endpoint, so it can't use `[Authorize]`. The signature *is* its authentication: a request without a valid one gets a 400 before any code touches the database. "Anonymous" here means "not a signed-in user", not "unauthenticated".

## 4. At least once: an idempotent consumer
Stripe retries anything that isn't a 2xx, for up to 3 days. A slow answer counts as a failure, so the same event can arrive twice, even at the same moment. Handling it twice would release stock twice.

The fix is in `StripeWebhookService.cs:47`. The first thing each transaction does is insert the event's id into `StripeEvents`, whose primary key is that id:
- The first copy inserts it and holds a lock on that key until it commits.
- A second copy's INSERT waits on that lock. When the first commits, the INSERT fails with SQL Server error 2627, "duplicate key", which line 52 turns into `WebhookOutcome.Duplicate`.
- If the first copy fails and rolls back, its claim disappears with it, so Stripe's retry is handled normally.

The test `Two_copies_at_the_same_moment_are_handled_once` (line 104) fires four copies at once and checks that stock moved once.

Why not "check if it exists, then insert"? Two requests can both check, both see nothing, and both insert. A unique key is the only check the database makes atomic. That's the same lesson as the cart's unique index and the order's idempotency key.

## 5. Pattern matching on a tuple
`StripeWebhookService.cs:58`:

```csharp
var handled = (e.Type, e.Data.Object) switch
{
    (EventTypes.ChargeRefunded, Charge charge) => await ChargeRefundedAsync(charge, ct),
    (EventTypes.RefundFailed, Refund refund) => await RefundFailedAsync(refund, ct),
    _ => false,
};
```

- `e.Data.Object` is typed `IHasObject`. Stripe.net picks the real class (`Charge`, `Dispute`…) from the JSON's `"object"` field.
- Each arm matches the event type **and** checks the object's class, binding it to a typed variable (`Charge charge`) in one step.
- `await` is allowed inside a switch expression's arms.

TS's closest equivalent is a discriminated union and a `switch (event.type)`. There the compiler narrows `event.data.object` for you, because Stripe's TS types are a union keyed on `type`. In C# the type test is explicit.

## 6. Events arrive in any order
Stripe doesn't promise order: `dispute.closed` can come before `dispute.created`.
- Each event carries `created`, the time Stripe made it, and the order stores the time of the event that set its dispute status (`DisputeUpdatedAt`).
- An older event is still marked handled but doesn't overwrite a newer status (line 114).
- The test `An_older_dispute_event_arriving_late_doesnt_overwrite_a_newer_one` sends them backwards.

## 7. Our own refund comes back
Every time *we* refund (a customer cancels), Stripe also sends `charge.refunded`. By then the order is already `Cancelled`, so line 81 returns early. Without that line, a cancel would release the stock a second time when its echo arrived.

## 8. Racing our own transaction
Checkout charges the card and then commits. Stripe's `payment_intent.succeeded` can arrive in between, when no committed order has that payment yet.

So the webhook doesn't refund an "orphan" on sight. It records it in `UnmatchedPayments`, and the background job in the next feature refunds it only if there's still no order 15 minutes later. That way, a fast webhook can't refund a perfectly good order.

The payment's `metadata.customer` (line 149) tells our charges apart from any other app's on the same Stripe account.

## 9. Filtered indexes, twice
`StoreDbContext.cs`:
- **Line 180:** a *unique* index on `Orders.PaymentId` that skips NULLs (`HasFilter("[PaymentId] IS NOT NULL")`). Every webhook looks orders up by payment id, and two orders can never share a charge.
- **Line 259:** a *work-queue* index on `UnmatchedPayments.CreatedAt` holding only rows that aren't resolved yet. The job's query reads a small index, and resolved rows stay as history without slowing it down.

## 10. A static array EF turns into `IN (…)`
`OrderService.cs:225` projects `!Disputes.Closed.Contains(o.DisputeStatus)` inside a LINQ query. EF can't call C# methods in SQL, but it recognizes `array.Contains(column)` and sends `[DisputeStatus] NOT IN ('won', 'lost', …)`. That's why `Disputes.Closed` (`Order.cs:108`) is a public field and not hidden inside `IsOpen`: EF translates expressions, not method calls.

## Trying it with real Stripe
1. Install the Stripe CLI: `winget install Stripe.StripeCLI`.
2. Run `stripe login`, which opens the browser for you to approve.
3. Start forwarding:
   ```
   stripe listen --forward-to localhost:5080/api/stripe/webhook
   ```
   It prints a `whsec_…`. Store it in your own terminal:
   ```
   dotnet user-secrets set "Payments:Stripe:WebhookSecret" "<whsec>" --project src/Storefront.Api
   ```
   Then restart the API.
4. Place an order, then refund it in the Stripe dashboard. The order turns Cancelled by itself.
5. Card `4000 0000 0000 0259` is always disputed. Its order shows the red "disputed" alert in admin, and Ship disappears.

## Exercise
`payment_intent.payment_failed` arrives when a charge fails. We don't handle it, because checkout already knows. Add it anyway, as a log line only:
- add the type to `Types`;
- add an arm that matches `PaymentIntent intent` and logs `intent.LastPaymentError?.Message` with a message template (`{PaymentIntentId}`, `{Reason}`);
- return `false`, so it isn't saved.

Then write the test: post the event and assert it's a 200 and **not** in `StripeEvents`. Why is returning `false` right here, and what would go wrong if every failed payment were saved?
