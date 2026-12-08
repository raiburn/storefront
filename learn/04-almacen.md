# Lesson 4 · Almacén: modeling stock you can trust

Part 1 is the database (stage 02-data), part 2 the API (stage 03-api), part 3 the screens (stage 04-web).

The big idea: **stock is not a number, it's a history.** The old `ProductVariant.Stock` could say 12, but not why. Now every change is a row in `StockMovements`, and `InventoryLevels.OnHand` is a fast running total of that ledger, like a bank balance and its statement.

## 1. Enums, and why we store them as text

`src/Storefront.Api/Data/Inventory.cs:38`

```csharp
public enum MovementType { OpeningBalance, Receipt, Issue, Adjustment, TransferOut, TransferIn }
```

A C# `enum` is a set of named **integers**: `OpeningBalance` is 0, `Receipt` is 1, and so on. That's different from TypeScript, where you'd usually write `type MovementType = "receipt" | "issue" | ...`, which is just strings.

By default EF would store the number. Then if someone inserts a new value in the middle of the enum, every old row silently changes meaning. So `StoreDbContext.cs:96` converts it:

```csharp
e.Property(m => m.Type).HasConversion<string>().HasMaxLength(20);
```

The column holds `'Receipt'`. It's readable in SQL, and the order of the enum doesn't matter any more. That's also why the migration's SQL can write `'OpeningBalance'` directly.

## 2. Rules the database enforces itself

The service will check "not enough stock" and return a nice 409. But a bug, a script or a future developer could skip the service. So the database is the last line of defense:

- **Check constraints** (`StoreDbContext.cs:87-89`): `[Reserved] >= 0 AND [Reserved] <= [OnHand]`. SQL Server rejects any row that breaks it, from any client.
- **Composite unique index** (`StoreDbContext.cs:80`): `new { i.WarehouseId, i.VariantId }` is an *anonymous type*, C#'s way to say "these two columns together". Like `{ warehouseId, variantId }` in TS. One existencia per variant per almacén.
- **Filtered unique index** (`StoreDbContext.cs:74`): `IsUnique().HasFilter("[IsFulfillment] = 1")`. Only rows where the flag is on take part in the uniqueness check, so any number of almacenes can be `0` but only one can be `1`. That's "at most one shipping almacén" in one line, with no trigger.

`InventoryDataTests.cs` proves each one against a real SQL Server by trying to break it and checking the constraint's name in the error.

## 3. Optimistic concurrency with `rowversion`

`Inventory.cs:33` and `StoreDbContext.cs:81`

Two admins both see "10 on hand" and both remove 8. Without protection, both saves succeed and the second one writes `2` over the first one's `2`: 16 units left the building, but the system says 2 are left.

`IsRowVersion()` makes a `rowversion` column, which SQL Server changes automatically on every update. EF then writes updates like:

```sql
UPDATE InventoryLevels SET OnHand = 2 WHERE Id = 7 AND RowVersion = 0x00000000000007D1
```

The second admin's `WHERE` matches no row, because the version moved, so EF throws `DbUpdateConcurrencyException`. The API (next stage) turns that into a 409: "someone else changed this, reload and try again". The test `A_stale_update_loses_instead_of_overwriting` plays out exactly this story with two `DbContext`s.

It's called *optimistic* because nothing is locked while the admin looks at the screen. We just check at save time. Pessimistic would be locking the row, which doesn't scale and is awkward on Lambda.

## 4. A data migration written by hand

`Data/Migrations/*_Almacen.cs`, around line 150.

EF compares the model to the snapshot and generates *schema* steps. It has no idea that the `Stock` numbers should move to another table. Worse, it put `DropColumn("Stock")` **first** and printed "may result in the loss of data". Always read that warning.

The fix was to move the drop to the end and put SQL in between with `migrationBuilder.Sql(...)`:

```csharp
migrationBuilder.Sql("""
    INSERT INTO InventoryLevels (WarehouseId, VariantId, OnHand, Reserved)
    SELECT w.Id, v.Id, v.Stock, 0
    FROM ProductVariants v CROSS JOIN Warehouses w
    WHERE w.Code = 'MAIN';
    """);
```

`"""…"""` is a C# 11 **raw string literal**: multi-line, no escaping, and the indentation of the closing `"""` is trimmed from every line. Closest TS equivalent is a template literal without the `${}`.

`Down` does the reverse in the safe order: add the column, fill it, then drop the tables. We tested both directions on a database that had real data.

Rule of thumb from `_config/conventions.md`: **data moves live in the migration, not in app startup code.** Migrations run once, in order, on every environment, so production gets exactly what your machine got.

## 5. Computed properties EF must ignore

`Inventory.cs:35`

```csharp
public int Available => OnHand - Reserved;
```

`=>` on a property is an *expression-bodied* getter: computed on every read, like a TS `get available() { return this.onHand - this.reserved; }`. There's no column for it, so `StoreDbContext.cs:82` says `e.Ignore(i => i.Available)`.

Careful: EF **can't translate** `Available` into SQL, because it only sees the compiled getter. That's why `CatalogService.cs:78` spells out `i.OnHand - i.Reserved` inside the query instead of using `i.Available`.

## 6. Aggregates inside a projection

`CatalogService.cs:76-78`

```csharp
v.Inventory.Where(i => i.Warehouse.IsActive).Sum(i => i.OnHand - i.Reserved)
```

That reads like in-memory LINQ, but because it's inside a query on `db.Products`, EF turns it into a correlated `SELECT SUM(...)` subquery. Nothing is loaded into memory. `Sum` over zero rows becomes `0`, so a variant with no existencias shows 0 in stock.

## 7. Tests that leave nothing behind

`InventoryDataTests.cs`, method `RolledBack`

```csharp
await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    await body(db);
}); // tx is disposed without Commit → rolled back
```

`await using` disposes at the end of the block (like `try/finally` calling `dispose()`). Disposing a transaction that was never committed rolls it back. It's wrapped in the execution strategy for the same reason as `TokenService.RotateAsync` in Lesson 3: `EnableRetryOnFailure` refuses hand-opened transactions otherwise. The tests hit that error first, which is the lesson repeating itself.

`Func<StoreDbContext, Task>` is the type of "an async function taking a db". In TS: `(db: StoreDbContext) => Promise<void>`.

# Part 2 · The API (stage 03-api)

Files: `src/Storefront.Api/Inventory/InventoryService.cs`, `Inventory/InventoryDtos.cs`, `Controllers/InventoryController.cs`, `Controllers/WarehousesController.cs`, `Common/`.

## 8. Switch expressions and `throw` expressions

`InventoryService.cs:148`

```csharp
var change = req.Type switch
{
    MovementType.Receipt => req.Quantity ?? throw InventoryException.Invalid("quantity", "A receipt needs a quantity."),
    MovementType.Issue => -(req.Quantity ?? throw ...),
    MovementType.Adjustment => (req.CountedQuantity ?? throw ...) - level.OnHand,
    _ => throw InventoryException.Invalid("type", "Use receipt, issue or adjustment..."),
};
```

A `switch` *expression* returns a value, like a lookup with logic in it. Each arm is `pattern => value`, and `_` is "anything else". The TS version is a nested ternary or an object map plus a fallback.

`x ?? throw ...` means "x, or if it's null, stop here". In C#, `throw` can be used as an expression, which TS still can't do.

The compiler also warns when a switch over an enum misses a case and has no `_` arm. That's the same exhaustiveness check you get from TS's `never`.

## 9. One `SaveChanges` is one transaction

`InventoryService.cs:164`

A receipt changes two things: the existencia's `OnHand`, and a new `StockMovement` row. They must save together or not at all. You don't need to write a transaction for that: **every `SaveChangesAsync` call runs all its INSERTs and UPDATEs in one transaction.** A transfer is two existencias and two movements, still one `SaveChangesAsync`, still all-or-nothing.

You only open a transaction yourself when the work needs **several** round trips. `UpdateWarehouseAsync` (line 80) is that case: it clears the old shipping almacén with `ExecuteUpdateAsync` (runs immediately, bypassing the change tracker) and *then* saves the new one. So it uses `BeginTransactionAsync` inside `CreateExecutionStrategy().ExecuteAsync(...)`, like Lesson 3.

## 10. Losing a race politely: exception filters and property patterns

`InventoryService.cs:285-292` and `:301`

```csharp
catch (DbUpdateConcurrencyException) { throw Conflict(StaleStock); }
catch (DbUpdateException e) when (IsUniqueViolation(e)) { throw Conflict(StaleStock); }

private static bool IsUniqueViolation(DbUpdateException e) => e.InnerException is SqlException { Number: 2601 or 2627 };
```

- **`catch … when (…)`** is an *exception filter*. The `catch` only runs if the condition is true; otherwise the exception keeps flying untouched, with its original stack trace. TS can't do this: you'd catch everything and re-throw.
- **`is SqlException { Number: 2601 or 2627 }`** is a *property pattern*: "is it a SqlException whose Number is 2601 or 2627?" in one expression. Like `e instanceof SqlException && (e.number === 2601 || e.number === 2627)`.

The test `Parallel_issues_never_oversell` fires 10 requests at once, each taking 3 of 10 units. The rules from part 1 work together here:
- Requests that read a stale `RowVersion` get a 409 "stock changed".
- Requests that read a current one but find too little stock get a 409 "only N available".
- At most 3 succeed, and the ledger still adds up.

## 11. A projection written once: `Expression<Func<…>>`

`InventoryService.cs:230`

```csharp
private static readonly Expression<Func<Warehouse, WarehouseDto>> ToWarehouseDto = w => new WarehouseDto(...);
```

A plain `Func<Warehouse, WarehouseDto>` is compiled code: EF can't look inside it, so it would load whole entities and map them in memory. Wrapping it in `Expression<…>` keeps it as a **data structure describing the code**, which EF translates into SQL columns. That lets one mapping serve `List`, `Create` and `Update` and still run in the database. The closest TS idea is passing a query builder object instead of a callback.

## 12. Tuples

`InventoryService.cs:243`

```csharp
private async Task<(Warehouse Warehouse, int VariantId)> ResolveAsync(...)
var (from, variantId) = await ResolveAsync(req.From, req.Sku, ct);
```

Return two things without declaring a class, then *deconstruct* them, like returning `[a, b]` or `{ a, b }` in TS and destructuring. The tests use tuples to compare several values in one assert: `Assert.Equal((10, 0, 10), (level.OnHand, level.Reserved, level.Available))`.

## 13. Abstract base classes and extension methods

- **`Common/AppExceptionHandler.cs:11`**: `abstract class AppException` can't be created on its own, only derived from. `AccountException` and `InventoryException` derive from it, and the one handler catches the base type: `exception is not AppException e`. That's the same as TS `abstract class`.
- **`Common/ClaimsExtensions.cs:12`**: `public static string Id(this ClaimsPrincipal user)`. The `this` on the first parameter makes it callable as `User.Id()`, as if `ClaimsPrincipal` had the method all along. TS has no equivalent: you'd write `userId(user)` or patch the prototype.
  - **Gotcha we hit:** an extension method only exists where its namespace is imported. `AuthController` failed to build with "'ClaimsPrincipal' does not contain a definition for 'Id'" until it got `using Storefront.Api.Common;`. When an extension method "disappears", check the usings first.

## 14. Tests with async setup: `IAsyncLifetime`

`tests/Storefront.Api.Tests/InventoryTests.cs:20`

xUnit creates a new instance of the test class for **every** test, and constructors can't be `async`. `IAsyncLifetime.InitializeAsync()` runs after the constructor and before each test. Here it signs in as admin and stores the token on the client. It's like Vitest's `beforeEach(async () => …)`.

# Part 3 · The screens (stage 04-web)

This part is React, which you know, so it's short. Here's what connects it to the C# side.

## 15. Types that mirror the C# records

`web/src/inventory/api.ts` declares `Movement`, `InventoryRow`… field by field from `InventoryDtos.cs`. ASP.NET Core turns `OnHandAfter` into `onHandAfter`, and the `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)` in `Program.cs` turns `MovementType.TransferOut` into `"transferOut"`. That's why the TS type is a union of strings, not numbers. `string?` in C# becomes `string | null` in TS, because the server sends `null`, not a missing field.

`Extract<MovementType, "receipt" | "issue" | "adjustment">` keeps just the three a person can record. That's the TS side of the `_ => throw` arm in the C# switch expression.

## 16. Showing the server's reason

`problemMessage()` in `api.ts` reads the ProblemDetails body that `AppExceptionHandler` writes: the first entry of `errors` for a 400, otherwise `title`. So the message the service wrote in C# (`$"Only {level.Available} of {req.Sku} available in {warehouse.Code}."`) is what the admin reads. The business rule lives in one place, and the UI doesn't duplicate it.

## Exercises

**Part 1.** 
Write a test in `InventoryDataTests` called `A_movement_can_not_leave_on_hand_negative` that inserts a `StockMovement` with `OnHandAfter = -1` inside `RolledBack`, and asserts the error names `CK_StockMovements_OnHandAfter`.

Hint: a movement needs a real `WarehouseId` and `VariantId`. Look at how `A_stale_update_loses_instead_of_overwriting` finds a variant, and at how `Main_almacen_exists_and_ships_online_orders` finds MAIN.

**Part 2.** Add `GET /api/warehouses/{code}` that returns one `WarehouseDto` or 404. Reuse `ToWarehouseDto` in the service (no new mapping code), add the action to `WarehousesController`, and write two tests in `InventoryTests`: one for MAIN, one for an unknown code.

Hint: `CreateWarehouseAsync` already ends with the query you need; `UpdateWarehouseAsync` shows how to 404 with `?? throw`.
