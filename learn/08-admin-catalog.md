# Lesson 8 · Admin products and variants

The catalog moves from the seed file into the app. An admin creates products, adds variants, changes prices and retires what isn't sold any more. Part 1 is the database, part 2 the API, part 3 the screens.

# Part 1 · The database (stage 02-data)

## 1. Collations: why `LIKE '[a-z]'` isn't case-sensitive by default

`StoreDbContext.cs:92` (SKU) and `:33` (slugs)

```sql
[Sku] COLLATE Latin1_General_BIN NOT LIKE '%[^A-Z0-9-]%'
```

A **collation** is SQL Server's rule for comparing text. The default on our database is case-insensitive (`…_CI_…`), so `'a' = 'A'` is true. That's why the admin search finds `ana@` when you type `ANA@` (lesson 7). Under that collation, the range `[A-Z]` also matches lowercase letters, so a SKU check without `COLLATE` would let `jkt-1` in.

`COLLATE Latin1_General_BIN` switches that one comparison to **binary**: characters are compared by their code, so `a` and `A` differ. The check reads "no character outside A–Z, 0–9 and dash".

TS has no equivalent setting: `"a" === "A"` is always false, and you opt *in* to ignoring case (`localeCompare` with `sensitivity: "base"`). SQL Server works the other way round.

## 2. Database defaults vs CLR defaults: the `bool` trap

`StoreDbContext.cs` (the `ProductVariant` comment) and migration `*_AdminCatalog.cs`

The obvious way to give `IsActive` a default is `e.Property(v => v.IsActive).HasDefaultValue(true)`. EF then has to decide, on every insert, whether to send your value or let the database use its default. It decides by comparing your value to the **CLR default** for `bool`, which is `false`. Equal means "not set", so EF leaves the column out of the INSERT.

The result: `new ProductVariant { IsActive = false }` sends nothing for that column, the database fills in `true`, and the variant you made inactive comes back active. No error is raised.

The fix here: no default in the model at all. C# sets `IsActive = true` in the class, and EF always sends the value. The **migration** alone gives existing rows `true` (`defaultValue: true`, edited by hand), because only old rows need a value when the column appears. `CatalogDataTests.An_inactive_variant_is_saved_inactive` guards this.

(EF 8+ also lets you configure a *sentinel*, `HasSentinel`, to change what "not set" means. Leaving the default out of the model is simpler.)

## 3. Backfilling in the migration without changing the model

The scaffolded migration wanted to give existing variants `CreatedAt = 0001-01-01` and `IsActive = false`. Both were edited by hand to `SYSUTCDATETIME()` and `true`. A migration is ordinary C# you own: review it and change it. `dotnet ef migrations has-pending-model-changes` still says "no changes", because it compares the *model* to the snapshot, not to the migration's SQL.

# Part 2 · The API (stage 03-api)

Files: `Catalog/AdminCatalogService.cs`, `Catalog/AdminCatalogDtos.cs`, `Controllers/AdminCatalogController.cs`.

## 4. A rowversion as a token the client holds

`AdminCatalogService.cs:212` (`ExpectVersion`)

In lessons 4 and 7, `rowversion` caught two *requests* racing on the server. Here the race is slower: two admins open the same product, and both edit for a minute. So the version has to travel:

1. `GET` returns `version`: the 8 bytes of `RowVersion` in base64 (`"AAAAAAAAB9A="`).
2. The page keeps it and sends it back with the `PUT`.
3. The service tells EF "this is the version the user saw":

```csharp
db.Entry(entity).Property("RowVersion").OriginalValue = bytes;
```

`SaveChanges` writes `UPDATE … WHERE Id = @id AND RowVersion = @originalValue`. If the other admin saved in between, the row's version changed, the UPDATE matches 0 rows, and EF throws `DbUpdateConcurrencyException`. `SaveAsync` (line 244) turns that into a 409: "Someone changed this while you were editing."

HTTP has a standard form of this: an `ETag` header and `If-Match`. Putting the version in the body is the same idea and easier to see.

## 5. POST vs PUT, and the status codes that go with them

`AdminCatalogController.cs`

- **POST `/products`** creates: the server picks the id. It returns **201 Created** with `CreatedAtAction(nameof(Get), new { id }, product)`, which also sets `Location: /api/admin/products/1002`.
- **PUT `/products/{id}`** replaces the editable fields at a URL the client already knows. It returns **200** with the result.
- **DELETE `/categories/{id}`** returns **204 No Content**: done, nothing to say.
- `{id:int}` is a **route constraint**: `/products/abc` doesn't match the route at all, so it's a 404, not a binding error.

Admin URLs use ids and not slugs, because the slug is one of the things you can edit.

## 6. Validation in three layers

1. **Data annotations** on the request records (`AdminCatalogDtos.cs`): `[Required]`, `[StringLength]`, `[RegularExpression(CatalogFormats.Slug)]`, `[Range]`. `[ApiController]` turns a failure into a 400 before your code runs.
2. **Service rules**: things an attribute can't know. Does the category exist? Has the price more than 2 decimals (`decimal.Round(price, 2) != price`)? Is the SKU in use?
3. **The database**: unique indexes and check constraints. It's the only layer that sees every writer, including two requests at the same moment.

`SaveAsync` maps the third layer back to good messages. A unique violation (SQL error 2601/2627) becomes a 409, worded by *which index* was hit: `IX_ProductVariants_Sku` means "That SKU is already used". `AdminCatalogTests.Two_admins_taking_the_same_slug_at_once_get_one_201_and_one_409` fires both creates together and checks that the database picks one winner.

## 7. Slugs: Unicode normalization

`AdminCatalogService.cs:30` (`Slugify`)

```csharp
foreach (var c in text.Normalize(NormalizationForm.FormD))
    if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
```

`ñ` can be stored as one character, or as `n` plus a combining tilde. **FormD** ("decomposed") always picks the second form. Dropping the combining marks then leaves plain letters: "Cinturón Añil" → "Cinturon Anil" → `cinturon-anil`. The TS twin in `web/src/admin/catalogApi.ts` does the same with `normalize("NFD").replace(/\p{M}/gu, "")`, so the slug the page previews is the one the API would make.

`[GeneratedRegex("[^a-z0-9]+")]` on a `partial` method makes the compiler write the regex code at build time, instead of the regex being parsed and compiled at run time. It's a C# source generator.

## 8. "Is it used?" as `EXISTS`, and `MIN` over nothing

`AdminCatalogService.cs:83`

```csharp
Locked = db.StockMovements.Any(m => m.VariantId == v.Id) || db.OrderLines.Any(l => l.VariantId == v.Id)
```

Inside a `Select`, each `Any()` becomes an `EXISTS (SELECT 1 …)` subquery. SQL Server stops at the first matching row, and no rows travel to C#.

Line 63: `Min(v => (decimal?)v.Price)`. SQL's `MIN` over zero rows is `NULL`. With a plain `decimal`, EF would have nowhere to put the null and would throw. The cast to `decimal?` makes "no variants on sale" come back as `null`, which the list shows as "—".

## 9. The `[FromQuery]` prefix trap

`AdminCatalogController.cs:19`

The first version was `List([FromQuery] AdminProductQuery q)`, and `?q=belt` was silently ignored. When binding a whole class, ASP.NET Core first checks whether the request has keys starting with the *parameter's name*. `q` exists in the URL, so the binder used `q` as a prefix and looked for `q.Q`, `q.Page` and so on. It found none, and every property kept its default. No error was raised.

The fix is to name the parameter anything that isn't also a key (`query`). `AdminCatalogTests.The_list_shows_inactive_products_and_ones_without_variants_and_filters` caught it.

# Part 3 · The screens (stage 04-web)

## 10. A field that follows another until edited

`web/src/admin/ProductEditorPage.tsx:48` and `:106`: `slugEdited` starts `false` for a new product. Typing the name sets `slug: slugEdited ? f.slug : slugify(name)`. Typing in the slug field sets `slugEdited = true`, and from then on the name leaves the slug alone. An existing product starts with `slugEdited = true`, so renaming it never moves its address by accident.

## 11. Re-mounting a form with `key`

`ProductEditorPage.tsx`: `<Editor key={\`${product.id}:${product.version}\`} … />`. When **Reload** fetches a newer version, the key changes, so React throws away the old `Editor` and its form state and mounts a fresh one from the server's data. That's simpler than syncing state by hand with an effect.

## Exercise

**Duplicate a product.** Add `POST /api/admin/products/{id}/duplicate` that copies a product:

- the name becomes "… (copy)", the slug gets `-copy` (then `-copy-2` if taken);
- the copy starts **inactive**;
- each variant is copied with its SKU plus `-COPY`;
- stock is **not** copied (stock comes from receipts).

1. Write the test first in `AdminCatalogTests`. Duplicate a product with two variants, then assert the new slug, `isActive == false`, two variants with the new SKUs, and `available == 0`.
2. Make it 201 with a `Location` header (`CreatedAtAction`).
3. What happens if `ABC-COPY` already exists? Decide, test it, and handle it in `SaveAsync`'s style.

Hints:
- Load with `AsNoTracking()` and build new entities. Don't try to re-add the loaded ones: they have ids.
- Why does the copy start inactive even if the original is active? Re-read spec rule 4.
