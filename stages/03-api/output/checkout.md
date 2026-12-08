# API: checkout and orders

Data: `../02-data/output/checkout.md`. Next stage: `04-web`.

## Endpoints (all need a signed-in user)
| Method | Path | |
| --- | --- | --- |
| GET | `/api/checkout/quote` | `{ cart, subtotal, shippingCost, total, currency, freeShippingFrom, canPlaceOrder }` |
| POST | `/api/orders` | `Idempotency-Key` header + `{ address, payment, expectedTotal }` → **201** with `Location`, or **200** with the same order when the key was used before. 400 validation (address, card, missing key), **402** declined, 409 empty cart / problem lines / total changed / sold out meanwhile |
| GET | `/api/orders?page&pageSize` | the customer's orders, newest first (page size up to 50) |
| GET | `/api/orders/{number}` | lines, address, totals, timeline, `canCancel`; 404 if it isn't theirs |
| POST | `/api/orders/{number}/cancel` | → the order; 409 unless `Paid` |

## How placing works (`Orders/OrderService.cs`)
1. Return the existing order if this key already made one.
2. Quote the cart (`CartService.GetAsync`, so the same problem rules apply). Then check it isn't empty, has no problem lines, and its total equals `expectedTotal`.
3. Inside the execution strategy and one transaction:
   - **Reserve** each line with one conditional `ExecuteUpdateAsync`: `SET Reserved += q WHERE … AND OnHand - Reserved >= q`. If it changes 0 rows, the stock is gone (409). SQL Server locks the row for the update, so the race in rule 5 has exactly one winner. That's simpler than RowVersion plus a retry loop, which the spec first suggested.
   - **Save** the order. A unique-index violation on the key means an identical request won a moment ago; ours rolls back and returns that order.
   - **Charge** through `IPaymentGateway`, with the idempotency key plus the attempt number. A decline throws a 402 and everything rolls back.
   - **Empty** the cart, save, commit.
   - If anything fails after the charge, a **compensating refund** runs before the error goes out.
4. Cancel: check `Paid`, release each line's reservation, record the event, save (RowVersion turns a concurrent cancel into a 409), refund, commit.

## Payments (`Payments/PaymentGateway.cs`)
- `IPaymentGateway` has `ChargeAsync` and `RefundAsync`.
- `FakePaymentGateway` is a singleton with Stripe's test numbers:
  - `4242 4242 4242 4242` approves;
  - `…0002` declines;
  - `…9995` declines for insufficient funds;
  - an expired card declines;
  - any other number declines with a hint.
- It honours idempotency keys and never stores the card number.

## Settings
`Checkout` section, all optional: `Currency` (USD), `FlatShipping` (5), `FreeShippingFrom` (75). No secrets.

## Checks
- `dotnet build -warnaserror`: pass.
- `dotnet test`: 133 pass, including 21 new `OrderTests` HTTP tests that cover every spec rule:
  - two shoppers racing for the last unit;
  - two identical requests at once;
  - a price change between quote and order;
  - three kinds of declined card and an expired card;
  - the snapshot surviving catalog edits;
  - privacy, with 404 for someone else's order;
  - cancelling twice.

  The race tests ran 4 times in a row with no flakes.
- Order tests make their own products and deactivate them afterwards, and add opening-balance movements, so the catalog counts and the MAIN ledger check stay true.
- No pending model changes.

## Lesson notes
`learn/06-checkout.md` part 2: conditional updates for races, idempotency keys, a compensating action, interfaces and DI (`AddSingleton<IPaymentGateway, FakePaymentGateway>`), `[FromHeader]`, `CreatedAtAction`, 402, and `GetOrAdd` on `ConcurrentDictionary`.
