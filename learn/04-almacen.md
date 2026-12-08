# Lesson 4 · Almacén: modeling stock you can trust

Part 1 is the database (stage 02-data). Parts for the API and the screens get added as those stages land.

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

## Exercise

Write a test in `InventoryDataTests` called `A_movement_can_not_leave_on_hand_negative` that inserts a `StockMovement` with `OnHandAfter = -1` inside `RolledBack`, and asserts the error names `CK_StockMovements_OnHandAfter`.

Hint: a movement needs a real `WarehouseId` and `VariantId`. Look at how `A_stale_update_loses_instead_of_overwriting` finds a variant, and at how `Main_almacen_exists_and_ships_online_orders` finds MAIN.
