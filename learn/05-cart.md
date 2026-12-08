# Lesson 5 · Cart

Part 1 is the database (stage 02-data). The API and the screens get added as those stages land.

## 1. Composite primary keys

`StoreDbContext.cs:127`

```csharp
e.HasKey(i => new { i.CartId, i.VariantId });
```

Most tables have one `Id` column. A cart line doesn't need one: what makes a line unique is "this variant in this cart". Making that pair the primary key means SQL Server itself refuses a second line for the same variant. That's spec rule 2, enforced by the database. The service will still *add to the existing line*, but a bug can't create a duplicate. The closest TS idea is a `Map` keyed by `` `${cartId}:${variantId}` ``.

## 2. Keys the app makes: `ValueGeneratedNever`

`StoreDbContext.cs:117`

`Cart.Id` is a `Guid` set in C# (`= Guid.NewGuid()`), because the same value goes in the guest's cookie before or as the row is saved. `ValueGeneratedNever()` tells EF not to expect SQL Server to generate it. Compare `InventoryLevel.Id`, an `int` identity the database numbers.

Why a Guid and not an int for a cart? Guessing someone's cart id has to be impossible: 122 random bits. An int (1, 2, 3…) would let anyone read the next cart.

## 3. A unique index that ignores nulls

`StoreDbContext.cs:119`

```csharp
e.HasIndex(c => c.UserId).IsUnique().HasFilter("[UserId] IS NOT NULL");
```

Same trick as the shipping almacén in Lesson 4: only rows matching the filter take part. Signed-in customers get one cart each; guest carts (`UserId` null) can be as many as there are visitors.

## 4. A `const` inside SQL

`StoreDbContext.cs:132`

```csharp
t.HasCheckConstraint("CK_CartItems_Quantity", $"[Quantity] BETWEEN 1 AND {MaxCartQuantity}");
```

`MaxCartQuantity` is a `public const int` on `StoreDbContext`. The service, the tests and the check constraint all use it, so "10" is written once. `const` values are baked in at compile time, like a TS `as const` literal. The `[InlineData(StoreDbContext.MaxCartQuantity + 1)]` in the tests works only because it's a `const`: attribute arguments must be known when compiling.

## 5. Raw SQL that's still safe: `ExecuteSqlAsync` with `$"…"`

`tests/Storefront.Api.Tests/CartDataTests.cs`

```csharp
await db.Database.ExecuteSqlAsync($"INSERT INTO CartItems (...) VALUES ({cart.Id}, {variant}, 1, 64, SYSUTCDATETIME())");
```

This looks like string interpolation building SQL, which is normally how SQL injection happens. But `ExecuteSqlAsync` takes a `FormattableString`, not a `string`. EF sees the holes separately and sends each `{…}` as a **parameter** (`@p0`, `@p1`). It's the same idea as a tagged template literal in JS (`` sql`… ${id}` ``). The test uses raw SQL on purpose, to get past EF's change tracker and hit the database's primary key directly.

## Exercise

Spec rule 10 says a guest cookie that doesn't match a cart gets a fresh empty cart. Before the API exists, write a **data** test in `CartDataTests` showing why the API must look the cart up by id **and** `UserId == null`. Inside `api.RolledBack`, create a cart that belongs to a user, then show that `db.Carts.Where(c => c.Id == thatId && c.UserId == null)` finds nothing. In the API stage, this is what stops a guest cookie from opening a customer's cart.
