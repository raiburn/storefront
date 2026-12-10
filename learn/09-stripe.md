# Lesson 9 · Paying with Stripe

The fake gateway from lesson 6 gets a real sibling. Card numbers stop reaching our server, the bank can ask the shopper to confirm (3-D Secure), and Stripe being down is a 503 instead of a crash.

Files: `src/Storefront.Api/Payments/*`, `Orders/OrderService.cs`, `Orders/OrderDtos.cs`, `Program.cs`, `web/src/orders/payment.tsx`.

## 1. Why the card never reaches us

Before, the checkout form posted the card number and CVC to our API. With a real provider, that would make our server part of the card system: PCI DSS's longest questionnaire, and real liability if logs or memory leak a number.

Now Stripe's own field (an iframe from Stripe's domain) takes the card. Stripe.js turns it into a **payment method** (`pm_…`), and only that id comes to us. `PaymentDto` (`OrderDtos.cs:27`) makes the old way fail loudly:

```csharp
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record PaymentDto(string? PaymentMethodId, string? PaymentIntentId) : IValidatableObject
```

By default System.Text.Json **ignores** JSON fields the type doesn't have, the same as `JSON.parse` + a TS type. `Disallow` turns an unknown field (`"number": "4242…"`) into a 400, so an old page can't send card data without anyone noticing. `IValidatableObject.Validate` is for rules about two fields together ("exactly one of these"); it runs after the attributes pass.

## 2. A closed set of results: records with a private constructor

`PaymentGateway.cs:27`

```csharp
public abstract record ChargeResult
{
    private ChargeResult() { }
    public sealed record Approved(string PaymentId) : ChargeResult;
    public sealed record Declined(string Reason) : ChargeResult;
    public sealed record NeedsAction(string PaymentIntentId, string ClientSecret) : ChargeResult;
}
```

In TS you'd write a discriminated union: `type ChargeResult = { kind: "approved"; paymentId: string } | { kind: "declined"; … }`. C# has no union type yet. This is the usual stand-in:

- The constructor is **private**, so only the nested records can derive from it. Nobody can add a fourth case elsewhere.
- They're `sealed`, so nothing derives from them either.

Using it is **pattern matching** (`OrderService.cs:147`):

```csharp
switch (charge)
{
    case ChargeResult.Approved approved: chargedId = order.PaymentId = approved.PaymentId; break;
    case ChargeResult.Declined declined: throw new OrderException(402, declined.Reason);
    case ChargeResult.NeedsAction action: throw new PaymentActionRequiredException(action.PaymentIntentId, action.ClientSecret);
}
```

The old `ChargeResult(bool Approved, string? PaymentId, string? DeclineReason)` allowed nonsense, like approved with no id. Each case now carries exactly the data it has.

Property patterns go further. `FakePaymentGateway.cs` matches `case PaymentSource.Method { Id: Visa or "pm_card_mastercard" }:` (a type, a property and an *or* pattern in one line). At line 62, `case PaymentSource.Intent { Id: var id } when …` adds a condition.

## 3. 3-D Secure: confirm on the server, inside the transaction

Some banks (most in Mexico and Europe) want the shopper to confirm in their app. Stripe answers `requires_action` instead of `succeeded`. The flow:

1. The page sends `pm_…`. Inside the order transaction, `StripePaymentGateway` creates **and confirms** a PaymentIntent in one call.
2. The answer is `requires_action`, so we throw `PaymentActionRequiredException`. The transaction **rolls back**: no reservation, no order. The response is a 402 with `clientSecret`.
3. The page calls `stripe.handleNextAction({ clientSecret })`, and Stripe shows the bank's screen.
4. The page places the order again with `paymentIntentId` and the **same** idempotency key. Our server reserves again, then *confirms* the waiting intent (`StripePaymentGateway.cs:72`).

`ConfirmationMethod = "manual"` (line 47) is what makes step 4 ours. Without it, Stripe would finish the payment the moment the bank says yes, **before** we reserved stock: money taken for an order that might fail. With it, the charge still happens inside our all-or-nothing transaction.

Before confirming, the server checks that the intent belongs to this customer (`metadata[customer]`), for this amount, and is waiting. Otherwise a shopper could pay a $200 cart with an intent approved for $20, or finish someone else's payment.

The idempotency key ends in `:charge` or `:confirm` (`OrderService.cs:144`). Stripe rejects a key reused with different parameters, so the two halves need different keys.

## 4. Exceptions that mean an HTTP status

`PaymentUnavailableException` derives from `AppException(503, …)`. The handler from lesson 3 turns any `AppException` into ProblemDetails, so Stripe being down is a 503 from checkout *and* from cancel (the refund), with no try/catch in either.

`AppException` grew a `virtual Extensions` property. `PaymentActionRequiredException` overrides it to add `requiresAction`, `paymentIntentId` and `clientSecret` to the body. That's the C# version of adding fields to an error object.

`StripePaymentGateway.Call` (line 123) decides what "down" means:

```csharp
catch (StripeException e) when (e.HttpStatusCode >= HttpStatusCode.InternalServerError || e.HttpStatusCode == HttpStatusCode.TooManyRequests || …)
catch (OperationCanceledException e) when (!ct.IsCancellationRequested) // HttpClient's timeout, not the shopper leaving
```

The `when` filters are what matter here:
- A cancelled request whose token *was* cancelled is the shopper closing the tab: let it bubble.
- A cancellation with a live token is HttpClient's timeout: Stripe is slow.
- A 400 from Stripe means *our* request is wrong. That's a bug, so it stays a 500 and shows up in the logs instead of looking like an outage.

## 5. Options checked at startup

`Program.cs:37`: `AddOptions<PaymentsOptions>().BindConfiguration("Payments").ValidateOnStart()`, plus `PaymentsOptionsValidator` (`PaymentsOptions.cs:35`).

Without `ValidateOnStart`, options are checked the first time something asks for them. Here that would be the first shopper's checkout, which would find out the key is missing. With it, `dotnet run` itself stops:

```
Payments:Stripe:SecretKey must be a Stripe secret key (sk_test_… or sk_live_…). Set it with dotnet user-secrets.
```

`IValidateOptions<T>` is the version for rules that span fields ("both keys from the same mode"); `[Required]` with `ValidateDataAnnotations()` covers single fields (the Jwt options do that). The TS habit this replaces is a zod schema parsed on boot: `const env = Env.parse(process.env)`.

## 6. Choosing an implementation from configuration

`Program.cs:42`

```csharp
builder.Services.AddSingleton<FakePaymentGateway>();
builder.Services.AddHttpClient<StripePaymentGateway>(…);
builder.Services.AddTransient<IPaymentGateway>(sp => sp.GetRequiredService<IOptions<PaymentsOptions>>().Value.Provider switch
{
    PaymentProvider.Stripe => sp.GetRequiredService<StripePaymentGateway>(),
    _ => sp.GetRequiredService<FakePaymentGateway>(),
});
```

Both classes are registered, and a **factory lambda** picks one when `IPaymentGateway` is asked for. `OrderService` still just asks for `IPaymentGateway` and never knows which it got. That's the point of the interface from lesson 6.

Why not `if (config["Payments:Provider"] == "Stripe")` while registering? Because the tests change settings through `WebApplicationFactory`, and a value read during startup code can be read before those settings apply. The lambda reads the options when they're final.

## 7. `HttpClient` lifetimes and `IHttpClientFactory`

`AddHttpClient<StripePaymentGateway>` makes the gateway a **typed client**: each one gets an `HttpClient` from a pool the factory manages.

- `new HttpClient()` per call can run out of sockets under load.
- One static `HttpClient` forever never notices DNS changes.

The factory recycles handlers every couple of minutes, which avoids both problems. Stripe.net accepts the client through `new SystemNetHttpClient(http, maxNetworkRetries: 2)`. Its automatic retries are safe *only* because every call carries an idempotency key.

## 8. Money crosses the boundary as integers

`StripePaymentGateway.cs:112`

```csharp
public static long ToMinorUnits(decimal amount)
{
    var cents = amount * 100m;
    if (cents <= 0 || cents != decimal.Truncate(cents)) throw new ArgumentOutOfRangeException(…);
    return (long)cents;
}
```

Stripe counts USD in cents (`4550` for $45.50), like most payment APIs. `decimal` is base-10, so `45.50m * 100m` is exactly `4550`. In JS, `0.07 * 100` is `7.000000000000001`, which is why the web code's `Math.round(amount * 100)` is only for Stripe's display, and the server's number is the one charged. A fraction of a cent here is a bug upstream, so we throw instead of rounding it away.

## 9. Testing against Stripe without Stripe

Three layers in `StripeGatewayTests.cs`:

1. **stripe-mock in Docker**, started by Testcontainers like SQL Server (line 21 waits until it answers 401). It checks every request against Stripe's published API. It is not the real Stripe, though: it accepted `automatic_payment_methods` next to `confirmation_method=manual`, which the real API refuses. Section 10 has the story.
2. **A recording `DelegatingHandler`** (line 211) sits between the SDK and the network. It writes down every request, so tests can assert `amount=4550`, `confirmation_method=manual` and the `Idempotency-Key` header. It's the C# version of an axios interceptor.
3. **Canned responses**: a fake `HttpMessageHandler` returns Stripe's JSON for a decline, `requires_action`, a 500. stripe-mock can't produce those, but the real SDK still parses them.

No keys and no network, so CI stays secret-free.

## 10. What only the real Stripe caught

The manual check in test mode found three bugs that 213 green tests missed. All three were API versions moving on:

1. **The card form never appeared.** Stripe.js (version "endive") no longer accepts `paymentMethodTypes` in `elements()`; it was renamed `allowedPaymentMethodTypes`. Stripe.js throws, `<Elements>` swallows the error, and the page shows the loading skeleton forever. The fix is in `web/src/orders/payment.tsx` (the `options` memo). The `PaymentElement` also got an `onLoadError` handler now, so a failure like this shows a message instead of a grey box.
2. **"You may only specify one of these parameters: automatic_payment_methods, confirmation_method."** stripe-mock didn't check this rule; the real API does.
3. **Without either, Stripe wanted a `return_url`.** It uses every method enabled in the Dashboard, and some of them redirect. The fix names cards outright with `AllowedPaymentMethodTypes = ["card"]` in `StripePaymentGateway.ChargeAsync`. The Stripe.net 53 property has the same rename as Stripe.js, and the old `PaymentMethodTypes` doesn't compile any more.

The lesson: a mock proves the requests have the right *shape*, not that the *combination* is allowed. That's why the spec asked for a manual check with real test keys. In TypeScript terms, the types matched (each field is valid), but a runtime rule across fields didn't.

## 10. A Promise a dialog settles (web)

`web/src/orders/payment.tsx:156`

```ts
authenticate: () => new Promise<Authenticated>((resolve) => setCheck(() => resolve)),
```

Checkout `await`s `authenticate()` whether it's Stripe's bank page or our test dialog. For the dialog, the promise's `resolve` is stored in state, and the Approve and Fail buttons call it. Note `setCheck(() => resolve)`: passing `resolve` alone would make React call it as an updater function.

## Exercise

**Show the card's brand and last 4 digits on the order.** Stripe knows them (`PaymentMethod.Card.Brand`, `.Last4`), and they're safe to store.

1. Add nullable `CardBrand` (20) and `CardLast4` (4, check constraint: 4 digits) to `Orders`, with a migration.
2. Add them to `ChargeResult.Approved`. The fake returns `visa` and `4242` for `pm_card_visa`. Stripe: expand `payment_method` on the PaymentIntent (`Expand = ["payment_method"]`) and read `intent.PaymentMethod.Card`.
3. Show "Visa ending 4242" on the order page.
4. Test it with a canned PaymentIntent that has an expanded `payment_method`. Does stripe-mock accept `expand[]=payment_method`?
