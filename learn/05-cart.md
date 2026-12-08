# Lesson 5 · Cart

Part 1 is the database (stage 02-data), part 2 the API (stage 03-api), part 3 the screens (stage 04-web).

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

# Part 2 · The API (stage 03-api)

Files: `src/Storefront.Api/Carts/CartService.cs`, `Carts/CartDtos.cs`, `Controllers/CartController.cs`, and the merge in `Controllers/AuthController.cs`.

## 6. Patterns: `is < 1 or > 10`, tuples and properties

C# pattern matching goes well beyond `switch (x) { case 1: }`:

- **Relational and `or` patterns**, `CartService.cs:23`: `if (quantity is < 1 or > MaxQuantity)`. That reads like English, and is TS's `quantity < 1 || quantity > MAX`.
- **A switch over a tuple**, `CartService.cs:167`:
  ```csharp
  CartProblem? problem = (r.Active, r.Available) switch
  {
      (false, _) => CartProblem.Unavailable,
      (_, <= 0) => CartProblem.OutOfStock,
      (_, var a) when a < r.Quantity => CartProblem.NotEnoughStock,
      _ => null,
  };
  ```
  The arms are tried top to bottom, `_` means "anything", `var a` captures the value, and `when` adds a condition. Four rules in five lines, in priority order.
- **Property patterns**, `CartService.cs:208`: `owner switch { { UserId: { } userId } => …, { GuestCartId: { } guestId } => …, _ => … }`. `{ } userId` means "not null, and call it `userId`". It's TS narrowing (`if (owner.userId) {…}`) and destructuring in one step.

## 7. `with`: copying a record with one change

`AuthController.cs:68`: `auth with { CartNotes = notes }` makes a new `AuthResponse` equal to `auth` except for `CartNotes`. Records are meant to be immutable, so you copy instead of mutating. Same as `{ ...auth, cartNotes: notes }` in TS.

`CartNotes` was added as an **optional positional parameter** (`IReadOnlyList<string>? CartNotes = null`), so every existing `new AuthResponse(token, expires, user)` still compiles.

## 8. Record equality, and the list gotcha

Records get `Equals` for free: two `CartLineDto`s with the same values are equal. That's why `Assert.Equal(expected.Items, actual.Items)` works line by line.

But a record holding a `List` compares that list **by reference**. The first test run failed with "Expected CartDto { … } / Actual CartDto { … }": identical printouts, not equal, because each side had its own `List` object. `CartTests.cs:75` (`SameCart`) compares the parts instead. TS would have the same problem with `===` on two arrays.

## 9. A `const` inside attributes

`CartDtos.cs:38`: `[Range(1, StoreDbContext.MaxCartQuantity)]`. Attribute arguments must be compile-time constants, so `MaxCartQuantity` has to be a `const`, not a `static readonly`. The 10 now lives in one place, shared by the attribute, the service, the check constraint and the tests.

## 10. Bulk deletes: `ExecuteDeleteAsync`

`CartService.cs:74`: `db.CartItems.Where(…).ExecuteDeleteAsync(ct)` sends one `DELETE … WHERE` straight to SQL Server, with no loading of rows and no change tracker. It's fast, but it doesn't touch tracked entities, so it's used where nothing is loaded.

## 11. Work the retry strategy may run twice

`CartService.cs:95-97`: the merge runs inside `CreateExecutionStrategy().ExecuteAsync(…)`, like Lesson 3's token rotation. New here is what happens if a transient error makes the strategy **run the lambda again**: anything it built up must start clean. So the merge clears its `notes` list and the change tracker first. Without that, a retry could double the notes or re-add lines.

## 12. Open endpoints with an optional token

`CartController` has `[AllowAnonymous]`, but `UseAuthentication()` still reads a Bearer token when one is sent. So `User` is the customer if the token is valid, and anonymous otherwise. The trap: an **expired** token also looks anonymous, and the customer would suddenly see an empty guest cart. `CartController.cs:52` checks for that. A token was sent but didn't authenticate, so the answer is 401, and the web app refreshes and retries.

# Part 3 · The screens (stage 04-web)

## 13. The cookie the web app never touches

The guest cart works without one line of cookie code in React. The API sets `sf_cart` as **HttpOnly**, so JavaScript can't read it, and the browser sends it with every `/api` request on its own (`credentials: "same-origin"` in `apiFetch`). The React side only knows "there is a cart". That's the payoff of keeping identity on the server.

## 14. Load once the session is known

`CartProvider` waits for `loading` from `AuthProvider` before asking for the cart. If it didn't, the page would first load the **guest** cart and a moment later the **customer's**, flashing the wrong contents. The test "loads the customer's cart with their token once the session is known" checks that there's exactly one call, and that it carries the Bearer token.

## 15. The server owns the math

The cart page never multiplies prices. `lineTotal`, `subtotal` and `itemCount` come from `CartService.ReadAsync`, computed in `decimal`. In JS, `0.1 + 0.2` isn't `0.3`, so money math in the browser is a bug waiting to happen.

## Exercises

**Part 1.** Spec rule 10 says a guest cookie that doesn't match a cart gets a fresh empty cart. Before the API exists, write a **data** test in `CartDataTests` showing why the API must look the cart up by id **and** `UserId == null`. Inside `api.RolledBack`, create a cart that belongs to a user, then show that `db.Carts.Where(c => c.Id == thatId && c.UserId == null)` finds nothing. In the API stage, this is what stops a guest cookie from opening a customer's cart.

**Part 2.** Add `GET /api/cart/count` that returns just `{ itemCount }` for the cart badge, without building the full cart. Reuse `FindIdAsync`, then sum `Quantity` in SQL with `SumAsync`. Test it for a guest with two lines and for an empty cart.

