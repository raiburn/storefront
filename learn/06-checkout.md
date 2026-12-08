# Lesson 6 · Checkout and orders

Part 1 is the database (stage 02-data), part 2 the API (stage 03-api), part 3 the screens (stage 04-web).

## 1. Numbers from a sequence

`StoreDbContext.cs:142` and `:147`

```csharp
b.HasSequence<int>(OrderNumberSequence).StartsAt(FirstOrderNumber);
e.Property(o => o.Number).HasDefaultValueSql($"CONCAT('SF-', NEXT VALUE FOR {OrderNumberSequence})");
```

A **sequence** is a counter that lives in SQL Server. It isn't tied to a table the way an identity column is. Each `NEXT VALUE FOR` hands out the next number, even to two requests at the same instant. The column's default fills `Number` on insert, and EF reads the generated value back into `order.Number` in the same round trip (`OUTPUT INSERTED…`).

A sequence never gives a number back. When an insert rolls back, that number is simply skipped. You saw this in the browser check: the declined attempt used `SF-100001`, and the paid order became `SF-100002`. Gaps are fine for order numbers, but repeats would be a disaster. In TS terms, it's a counter that only ever goes up and lives in the database, so every Lambda instance shares it.

## 2. Complex types: an address without its own table

`StoreDbContext.cs:161`

`ShippingAddress` has no `Id` and no table. `ComplexProperty` flattens it into the `Orders` table as `Address_FullName`, `Address_City` and so on. In C# you still write `order.Address.City`. Use it for values that belong to one owner and are never shared: an order's address is a copy, not a link to an address book. The TS equivalent is a nested object type that you store spread into the parent row.

## 3. History keeps its copy: `SET NULL`

`StoreDbContext.cs:191`

Cart lines cascade-delete with their variant, because carts aren't history. Order lines must survive, so `OrderLine.VariantId` is nullable with `OnDelete(SetNull)`. The line keeps its own copies of SKU, name and price (spec rule 8), and the link just goes blank. `OrderDataTests.Deleting_a_variant_keeps_the_order_line_and_its_snapshot` proves it.

## 4. Check constraints that do math

`StoreDbContext.cs:177`: `[Total] = [Subtotal] + [ShippingCost]`, and on lines `[LineTotal] = [UnitPrice] * [Quantity]`. If the code ever computes a total wrong, SQL Server refuses the row. That's only safe because the columns are `decimal(10,2)`. With `float`, `0.1 + 0.2` wouldn't equal `0.3`, and the check would fail on correct data.

# Part 2 · The API (stage 03-api)

Files: `Orders/OrderService.cs`, `Orders/OrderDtos.cs`, `Orders/CheckoutOptions.cs`, `Payments/PaymentGateway.cs`, `Controllers/OrdersController.cs`.

## 5. Let the database decide a race: a conditional update

`OrderService.cs:81-84`

```csharp
await db.InventoryLevels
    .Where(l => l.WarehouseId == warehouseId && l.VariantId == variantId && l.OnHand - l.Reserved >= quantity)
    .ExecuteUpdateAsync(s => s.SetProperty(l => l.Reserved, l => l.Reserved + quantity), ct);
```

This becomes one SQL statement: `UPDATE … SET Reserved = Reserved + @q WHERE … AND OnHand - Reserved >= @q`. SQL Server locks the row while it checks and writes, so "is there enough?" and "take it" can't be split apart. With one unit left and two shoppers, the first UPDATE changes 1 row and the second changes **0**. A return of 0 means "sold out" (409).

Compare Lesson 4, which read the row, checked it in C#, and relied on `rowversion` to catch a stale write. That works too, but the loser has to retry. Here there's nothing to retry. `OrderTests.Two_shoppers_racing_for_the_last_unit_one_wins` fires both orders at once with `Task.WhenAll` (like `Promise.all`).

## 6. Idempotency keys

The client sends an `Idempotency-Key` header, a random id per checkout attempt. The server keeps it on the order, with a **unique index on (UserId, IdempotencyKey)** (`StoreDbContext.cs:159`). That gives three layers:

- **Fast path:** a key that already made an order returns that order with 200, without charging again.
- **Race:** if two identical requests arrive together, both pass the first check. The second insert then hits the unique index, gets caught at `OrderService.cs:118`, rolls back, and returns the winner's order.
- **Payment:** the charge carries its own key (`OrderService.cs:127`), so the provider won't charge twice either.

`[FromHeader(Name = …)]` (`OrdersController.cs:28`) binds a header to a parameter, the way `[FromQuery]` binds the query string.

## 7. A compensating action

`OrderService.cs:138-141`

```csharp
catch when (chargedId is not null && number is null)
{
    await payments.RefundAsync(chargedId, CancellationToken.None);
    throw;
}
```

A database transaction can roll back rows, but it can't take back a card charge: that happened at another company. So if anything fails after the charge, the code **refunds**, then rethrows. This is the "saga" idea in miniature: for each step you can't roll back, write the step that undoes it.

`catch when (…)` is an exception filter (Lesson 4); with no exception type, it catches anything that matches the condition. `CancellationToken.None` makes sure the refund still runs even if the request was cancelled.

## 8. An interface and two implementations

`PaymentGateway.cs:24`, `Program.cs:34`

```csharp
builder.Services.AddSingleton<IPaymentGateway, FakePaymentGateway>();
```

`OrderService` asks for an `IPaymentGateway` and never names a provider. Moving to Stripe means writing `StripePaymentGateway : IPaymentGateway` and changing this one line. It's like typing a parameter as an interface in TS and passing any object that fits. The difference is that C# checks it by name (`: IPaymentGateway`), not by shape.

`AddSingleton` means one instance for the whole app. The fake has to be a singleton because it remembers charges in memory. `OrderService` stays `AddScoped` (one per request) because it holds a `DbContext`.

## 9. `ConcurrentDictionary.GetOrAdd`

`PaymentGateway.cs:53`: a singleton receives requests from many threads at once, and a plain `Dictionary` isn't safe for that. `GetOrAdd(key, factory)` returns the stored value, or runs the factory and stores the result. That's exactly "same key, same answer". JS is single-threaded, so it has no equivalent problem.

## 10. Status codes that say what happened

- `CreatedAtAction(nameof(Get), new { number }, order)` (`OrdersController.cs:31`) answers **201** with a `Location: /api/orders/SF-100002` header built from the `Get` route. `nameof` keeps working if the method is renamed.
- **402 Payment Required** for a decline (`OrderService.cs:128`). It's rarely used, but it's the exact meaning here.
- **404, not 403**, for someone else's order: a 403 would confirm that the number exists.

# Part 3 · The screens (stage 04-web)

## 11. When to make a new key

`web/src/orders/CheckoutPage.tsx:49` and `:90`. The page makes one key with `crypto.randomUUID()`, and keeps it if the request never got an answer (network error). Clicking again then is the *same* request, so it can't make a second order. As soon as the API **answers** (402, 409, 400), the next click is a *new* attempt and gets a new key. Without that, retrying with a different card would get back the cached decline.

## 12. The server still owns the money

Checkout shows `subtotal`, `shippingCost` and `total` from `GET /api/checkout/quote`, and sends back `expectedTotal`. If a price changed in between, the API says 409 and the page reloads the quote. The browser never adds prices up (Lesson 5).

## Exercises

**Part 1.** Write a data test showing that a rolled-back insert still uses up an order number. Add an order, save it, and keep its number inside `api.RolledBack`. Then, in a second `RolledBack`, add another order and check that its number is larger. (Hint: the first transaction rolled back, but the sequence moved anyway.)

**Part 2.** Add a `Checkout:MaxItemsPerOrder` setting (default 30) to `CheckoutOptions`, and make `PlaceAsync` reject a bigger cart with a 409 before reserving anything. Test it like `CartServiceTests` does: build the service yourself inside `api.RolledBack`, passing `Options.Create(new CheckoutOptions { MaxItemsPerOrder = 2 })`, so the shared app keeps its default.

**Part 3.** On the order page, show "Free shipping" in green when `shippingCost` is 0 and the subtotal reached the threshold. Write the Vitest test first.
