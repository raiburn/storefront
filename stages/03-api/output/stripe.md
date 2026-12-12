# API: Stripe payments

Spec: `../01-spec/output/stripe.md`. Data: `../02-data/output/stripe.md`. Next stage: `04-web`.

## What changed
- **`Payments/PaymentGateway.cs`**:
  - `PaymentSource` (`Method pm_…` | `Intent pi_…`) and `ChargeResult` (`Approved` | `Declined` | `NeedsAction`), both closed record hierarchies;
  - `ChargeRequest` carries a `CustomerId`;
  - `PaymentUnavailableException` (an `AppException`, so a 503 anywhere);
  - `IPaymentGateway.DashboardUrl`.
- **`Payments/PaymentsOptions.cs`**: `Payments:Provider` (`Fake` | `Stripe`), `Payments:Stripe:{SecretKey, PublishableKey, ApiBase, TimeoutSeconds}`. `PaymentsOptionsValidator` runs with `ValidateOnStart`: missing keys, swapped keys, or keys from different modes stop the API at boot.
- **`Payments/FakePaymentGateway.cs`**: answers to Stripe's test payment method ids. `pm_card_authenticationRequired` returns `NeedsAction` with a `pi_fake_…` intent, which confirms only once, for the same customer and amount.
- **`Payments/StripePaymentGateway.cs`** (Stripe.net 53.2.1, a typed `HttpClient` from `IHttpClientFactory`):
  - **Charge:** a PaymentIntent created and confirmed in one call (`confirm=true`, `confirmation_method=manual`, `allowed_payment_method_types=[card]`, `use_stripe_sdk`), with our idempotency key and `metadata[customer]`.
  - **3-D Secure, second half:** the intent is read first. Only this customer's intent, for this amount and currency, in `requires_confirmation`, gets confirmed.
  - **Refund:** a refund of the PaymentIntent with the key `refund:{id}`.
  - **Errors:** a `card_error` becomes `Declined` with Stripe's message. 5xx, 429, network errors and timeouts become `PaymentUnavailableException`. Anything else stays a 500 (a bug in our request).
  - **Amounts:** `ToMinorUnits` converts a decimal to cents exactly, and refuses fractions of a cent.
- **`Orders/OrderDtos.cs`**: `CardDto` is gone. `PaymentDto { paymentMethodId | paymentIntentId }` has `[JsonUnmappedMemberHandling(Disallow)]`, so card fields are a 400. `IValidatableObject` enforces exactly one of the two. Also new: `PaymentConfigDto`, and `AdminOrderDto.PaymentUrl`.
- **`Orders/OrderService.cs`**:
  - Builds the `PaymentSource` and pattern-matches the result: `Approved` keeps the payment; `Declined` is a 402; `NeedsAction` throws `PaymentActionRequiredException` (a 402 with `requiresAction`, `paymentIntentId` and `clientSecret`).
  - The idempotency key ends in `:charge` or `:confirm`, so the two halves never share one.
- **`Common/AppExceptionHandler.cs`**: `AppException.Extensions` are written into the ProblemDetails.
- **`GET /api/checkout/payment-config`** (anonymous): `{ provider, publishableKey, testMode }`.
- **`Program.cs`**: options plus validator; the fake as a singleton; `AddHttpClient<StripePaymentGateway>` with the timeout; `IPaymentGateway` chosen by a factory lambda from the options.

## Found while building
- **Payment methods on create.** Stripe.net 53 has no `PaymentMethodTypes`; it was renamed `AllowedPaymentMethodTypes`. First we used `automatic_payment_methods` with `allow_redirects=never`. stripe-mock accepted that, but the real API refuses it next to `confirmation_method=manual`, which the manual test-mode check found. Now we send `allowed_payment_method_types=[card]`, and a test asserts that `automatic_payment_methods` is never sent.
- **stripe-mock always answers `requires_payment_method`.** It proves that requests are accepted and responses parse, but not what declines or 3-D Secure mean. Those are covered with canned Stripe JSON through a fake `HttpMessageHandler`, so the real SDK still parses them.
- **A Testcontainers warning:** `ContainerBuilder()` without an image is obsolete. CI treats warnings as errors.

## Tests (213, up from 175)
- `StripeGatewayTests` (28 with theories), against stripe-mock `v0.207.0` in Docker and canned responses:
  - the create-and-confirm request in cents, with the key;
  - a refund with one key per payment;
  - a payment that isn't waiting is never confirmed;
  - `card_error` → decline;
  - `requires_action` → client secret;
  - only the customer's own waiting payment, for this amount, gets confirmed;
  - 500 and 429 → unavailable, and unreachable → unavailable;
  - cents conversion;
  - dashboard links;
  - the options validator.
- `CheckoutPaymentTests` (9): fake config by default; Stripe config never leaks `sk_`; Stripe without keys stops startup; card fields → 400; exactly one id; the 3-D Secure round trip (nothing kept, then the same key and intent finish the order); someone else's intent → 402; Stripe unreachable → 503 with nothing reserved.
- `PaymentGatewayTests`: 3-D Secure on the fake.
- `OrderTests` now pay with `pm_…` ids.

## Not tested here
Real Stripe test mode: it needs Oscar's keys. It's one manual check, written in the ship note.
