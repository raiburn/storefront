# Data: admin products and variants

Spec: `../01-spec/output/admin-catalog.md` (approved 2026-12-09). Next stage: `03-api`.

## Changed
Migration `*_AdminCatalog.cs`, entities in `Data/Entities.cs`:
- **`ProductVariants`**: `IsActive` (bit), `CreatedAt` (datetime2), `RowVersion`.
- **`Products`**: `UpdatedAt` (nullable), `RowVersion`.
- Check constraints (binary collation, so case counts):
  - **`CK_ProductVariants_Sku`**: uppercase letters, digits and dashes, not empty.
  - **`CK_Products_Slug`** and **`CK_Categories_Slug`**: lowercase letters, digits and dashes, not empty, no dash at either end.

## Old data
- `IsActive` and `CreatedAt` are filled for existing rows **by the migration only**: `defaultValue: true` and `defaultValueSql: SYSUTCDATETIME()`, edited by hand.
- They are deliberately *not* database defaults in the model. A `HasDefaultValue(true)` on a `bool` makes EF skip sending `false`, so a variant created inactive would come back active. A test guards against that.
- Checked on the local database: all 7 existing variants are active with a real `CreatedAt`.
- Before adding the format constraints, I checked that the local data had no bad SKUs or slugs. One test generated lowercase SKUs (`GONE-{guid}`); it's fixed.

## Seed
Unchanged.

## Checks
- `dotnet build -warnaserror`: pass.
- `CatalogDataTests`: 11 new tests (SKU and slug formats, category slug, inactive variant saved inactive, stale product edit refused). `OrderDataTests` still pass.
- No pending model changes. The migration applies to the local database.

## Lesson notes
For `learn/08-admin-catalog.md`: collations and why `LIKE '[a-z]'` isn't case-sensitive by default; database defaults vs CLR defaults (the bool sentinel trap); backfilling in a migration without changing the model; `rowversion` on two tables.
