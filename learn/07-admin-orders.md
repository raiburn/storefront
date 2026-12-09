# Lesson 7 · Admin orders

The store's side of an order: list every customer's orders, ship one (its reserved stock leaves the almacén as an `Issue` in the ledger), or cancel it with a reason. Part 1 is the database, part 2 the API, part 3 the screens.

# Part 1 · The database (stage 02-data)

## 1. Adding columns to a live table

Migration `*_AdminOrders.cs` adds `ShippedAt`, `Carrier` and `TrackingNumber` to `Orders`, all **nullable**. On SQL Server, adding a nullable column with no default is a quick metadata change: existing rows don't get rewritten, they just read as `NULL`. A `NOT NULL` column would need a default value for every old row. So when a field only exists for some rows ("only shipped orders have a carrier"), nullable is both the honest type and the safe migration.

In C#, `DateTime?` and `string?` mark the same thing for the compiler. That's like `shippedAt: string | null` in TypeScript (`web/src/orders/api.ts`).

## 2. A check constraint that ties two columns together

`StoreDbContext.cs:187`

```sql
([Status] = 'Shipped' AND [ShippedAt] IS NOT NULL) OR ([Status] <> 'Shipped' AND [ShippedAt] IS NULL)
```

"Shipped exactly when there's a ship date" is a rule about two columns at once. The database enforces it, so no bug in any future code path can leave a shipped order without a date. `OrderDataTests.Shipped_at_is_set_exactly_when_the_order_is_shipped` tries both wrong combinations. It's a `[Theory]` with two `[InlineData]` rows, which works like `it.each` in Vitest.

The constraint was safe to add to a live table because no order was `Shipped` yet. If some had been, the migration would have needed to fill `ShippedAt` first (an `UPDATE` in `Up`), or the `ADD CONSTRAINT` would fail.

## 3. "Who did it" foreign keys use `Restrict`

`StoreDbContext.cs:217`: `OrderEvent.ById` → the admin, with `OnDelete(Restrict)`. That's the same choice as `StockMovement.CreatedBy` in lesson 4. History must not lose its author, so deleting an admin who shipped orders is refused. `ById` is null when the customer acted.

# Part 2 · The API (stage 03-api)

## 4. Authorization on a whole class: 401 vs 403

`AdminOrdersController.cs:14`: `[Authorize(Roles = AppRoles.Admin)]` on the class applies to every action.

- **No token or a bad one → 401 Unauthorized** ("who are you?", authentication failed).
- **A valid customer token → 403 Forbidden** ("I know you, and you may not", authorization failed).

`AdminOrderTests.Admin_orders_need_the_admin_role` checks both. The test also confirms the order is still `Paid` afterwards: a 403 must not have done anything first.

## 5. Building a query in steps

`OrderService.cs:185-195`

```csharp
IQueryable<Order> orders = db.Orders;
if (status is not null) orders = orders.Where(o => o.Status == status);
if (!string.IsNullOrWhiteSpace(search))
    orders = orders.Where(o => o.Number.Contains(text) || o.User.Email!.Contains(text));
```

An `IQueryable` is a *description* of a query, not its results. Each `Where` adds to the description, and nothing runs until `ToListAsync` or `CountAsync`. Then EF writes **one** SQL statement with only the `WHERE` clauses you added. `Contains` becomes `LIKE '%…%'`, with any `%` or `_` in the search text escaped for you.

The TS version is a query builder (Knex, Drizzle): `let q = db.select().from(orders); if (status) q = q.where(...)`. It is **not** like `array.filter`, which runs immediately in memory. If you call `.ToList()` too early, EF loads every order and filters in C#. The result looks the same and is far slower.

Note the declared type `IQueryable<Order>`. With `var`, the variable would be `DbSet<Order>`, and assigning the result of `.Where` (an `IQueryable`) back to it wouldn't compile.

## 6. Two columns in one UPDATE, then reading inside the transaction

`OrderService.cs:236-245`

```csharp
var issued = await level.Where(l => l.Reserved >= quantity && l.OnHand >= quantity)
    .ExecuteUpdateAsync(s => s
        .SetProperty(l => l.OnHand, l => l.OnHand - quantity)
        .SetProperty(l => l.Reserved, l => l.Reserved - quantity), ct);
...
var onHandAfter = await level.Select(l => l.OnHand).SingleAsync(ct);
```

Shipping turns a reservation into an issue, so both numbers drop together. One statement means they can never get out of step. Lesson 6's conditional-UPDATE idea comes back here: `Reserved >= quantity` in the `WHERE` means "only if this order's units are still held". 0 rows changed means someone edited the stock by hand, so it's a 409 and everything rolls back.

The ledger needs `OnHandAfter`. The re-read can't be wrong, because the UPDATE took an exclusive lock on that row, and SQL Server holds it until our transaction commits. No other writer can change `OnHand` between our UPDATE and our SELECT. (SQL Server can also return the new value from the UPDATE itself with `OUTPUT inserted.OnHand`, but `ExecuteUpdateAsync` doesn't expose that, and the re-read is clearer.)

## 7. Two actors, one order: optimistic concurrency again

`OrderService.cs:340` (`SaveOrderAsync`) saves the order with its `RowVersion`. A customer cancelling while an admin ships means two transactions that both read the order as `Paid`. Whichever saves second updates 0 rows, because the `RowVersion` changed, and EF throws `DbUpdateConcurrencyException`, which becomes a 409. Its stock changes roll back with it, so the stock is never both released *and* issued.

`AdminOrderTests.A_cancel_and_a_ship_racing_leave_one_winner_and_consistent_stock` runs both with `Task.WhenAll` (line 269). It asserts one 200 and one 409, and stock that matches whoever won.

Both paths walk the lines in `LineNumber` order. Two transactions that lock rows in the same order can't deadlock, because neither holds a row the other needs first.

## 8. One private core, two public doors

`OrderService.cs:307`: `CancelCoreAsync(number, ownerId, byId, note, ct)`.

- **Customer** (line 172): `ownerId: userId, byId: null`. The `ownerId` filter makes someone else's order a 404.
- **Store** (line 275): `ownerId: null, byId: adminId`, and the reason goes into the note.

Named arguments (`ownerId: null`) make a call with two nullable strings readable; TS gets the same from passing an options object. The rule "only a paid order can be cancelled, and cancelling releases and refunds" now lives in one place. The existing customer-cancel tests passed unchanged, which is how you know the refactor kept the behavior.

## 9. An optional request body

`AdminOrdersController.cs:27`

```csharp
[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShipOrderRequest? req
```

By default, `[ApiController]` turns a POST with no body into a 400. Both ship fields are optional, so `{}` and no body at all should both work. `EmptyBodyBehavior.Allow` binds a missing body to `null`, and the service treats `req?.Carrier` as no carrier.

## 10. Enums from the query string

`AdminOrdersController.cs:19`: `OrderStatus? status`. `?status=paid` binds to `OrderStatus.Paid` (case doesn't matter), a missing status binds to `null` (no filter), and `?status=lost` fails model binding. `[ApiController]` then answers 400 before the action runs. In TS you'd parse this by hand, with zod's `z.enum([...]).optional()`.

## 11. Composition in a DTO

`OrderDtos.cs:62`: `record AdminOrderDto(OrderDto Order, string CustomerEmail, ...)`. The admin's view *contains* the customer's view instead of copying its 15 fields. If `OrderDto` gains a field, the admin gets it for free. The web side mirrors it as `{ order: Order; customerEmail: string; ... }`, which is why one `OrderDetails` component renders both.

## 12. A fake that behaves like the real thing (the bug the browser found)

`PaymentGateway.cs:59`. The fake gateway kept its charges in a `ConcurrentDictionary` in memory. After an API restart it had forgotten them, so refunding an older order threw, and the cancel became a 500. The tests never caught it, because they never restart the API.

A real provider never forgets a charge. The fix makes the fake act the same way: it refunds any id it could have issued (`fake_ch_…`). `PaymentGatewayTests` models the restart with two separate `FakePaymentGateway` instances.

The lesson: **a fake must keep the real thing's guarantees**, or it hides bugs. And on Lambda, "the API restarted" happens all the time. Anything kept in memory between requests is gone whenever a new instance starts.

# Part 3 · The screens (stage 04-web)

## 13. Filters in the URL

`web/src/admin/OrdersPage.tsx:26`: `useSearchParams()` keeps `status`, `q` and `page` in the address bar. Back and forward work, a filtered view can be bookmarked, and a reload keeps it. The search box keeps its own state and writes to the URL 300 ms after typing stops (line 47). That waiting is the debounce: the API isn't called on every keystroke.

## 14. A shared layout with a slot

`web/src/orders/OrderPages.tsx:104`: `OrderDetails({ order, side })`. `side` is a `ReactNode` slot. The customer passes a Cancel button, and the admin passes the Store card plus Ship/Cancel. This is the React version of the C# composition in section 11.

## Exercise

Add **"Mark shipped" for several orders at once** in the API only (no screen):

1. `POST /api/admin/orders/ship` with `{ numbers: string[] }` (1 to 20 numbers).
2. Ship each order in **its own** transaction by calling `ShipAsync`, and collect the results: `{ shipped: string[], failed: { number: string, reason: string }[] }`. One order with a missing reservation must not stop the others.
3. Write the test first in `AdminOrderTests`: three paid orders, zero the reservation of the middle one by hand (copy `Shipping_fails_whole_when_a_reservation_is_gone`), call the endpoint, and assert two shipped and one failed with the SKU in its reason.

Hints:
- Catch `OrderException` per order; let anything else propagate.
- Why one transaction *per order* and not one for all? Think about what a single bad order would do to the other 19.
