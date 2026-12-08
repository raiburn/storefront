# Data: almacén

Spec: `../01-spec/output/almacen.md` (approved 2026-12-07). Next stage: `03-api`.

## Added
New file `Data/Inventory.cs`:
- **`Warehouses`**: `Code` nvarchar(20) unique, `Name` nvarchar(100), `IsActive`, `IsFulfillment`. A filtered unique index (`WHERE [IsFulfillment] = 1`) means at most one almacén ships online orders. "Exactly one" (never zero) is the service's job in 03-api: you can only move the flag, not clear it.
- **`InventoryLevels`** (existencias): `WarehouseId` + `VariantId` unique, `OnHand`, `Reserved`, `ReorderPoint` (nullable), `RowVersion` (`rowversion`, concurrency token).
  - Check constraints: `OnHand >= 0`, `0 <= Reserved <= OnHand`, `ReorderPoint` null or `>= 0`.
  - Cascades when a variant is deleted; an almacén with existencias can't be deleted (Restrict).
- **`StockMovements`** (ledger, insert-only): `Type` stored as text (`Receipt`, `Issue`, `Adjustment`, `TransferOut`, `TransferIn`, `OpeningBalance`), signed `Quantity`, `OnHandAfter` (`>= 0`), `Reason` (200), `Reference` (100, optional), `CreatedAt`, `CreatedById` → AspNetUsers (null only for opening balances), `TransferId` pairing the two sides of a traspaso.
  - Indexes for the ledger screens: (WarehouseId, CreatedAt), (VariantId, CreatedAt), TransferId.
  - Every FK is Restrict: history can't disappear because an almacén, variant or user was deleted.

## Changed
- `ProductVariant.Stock` and `CK_ProductVariants_Stock` are **gone**; `ProductVariant.Inventory` lists its existencias.
- `CatalogService`: "in stock" and `VariantDto.Stock` are now `SUM(OnHand - Reserved)` over **active** almacenes (spec rule 9). The response shape is unchanged, so the web app needed no change.
- `SeedData`: variants are created without stock, then get an existencia in `MAIN` (reorder point 5) plus an opening-balance movement, the same shape the migration produces.

## Migration `20261208041118_Almacen.cs`
EF generated the column drop **first**, which would have destroyed the stock numbers ("An operation was scaffolded that may result in the loss of data"). Reordered by hand:
1. Create the three tables and indexes.
2. Insert almacén `MAIN` ("Main warehouse", active, fulfillment). Every database gets it, including a fresh one.
3. Copy each variant's `Stock` into an existencia in `MAIN`.
4. Write an `OpeningBalance` movement for each variant with `Stock > 0`, so every unit on hand is explained by the ledger.
5. Only then drop the check constraint and the `Stock` column.

`Down` re-adds `Stock` first, fills it with `SUM(OnHand)` across almacenes, then drops the tables.

**Checked on the local database** (which had the old data): up, down, up. After *up*: 7 existencias in MAIN with the same numbers as before (12, 0, 7, 20, 4, 9, 3) and 6 opening movements totalling 55. After *down*: the `Stock` column had exactly those numbers back.

## Checks
- `dotnet build -warnaserror`: pass.
- `dotnet test`: 50 pass (8 new in `InventoryDataTests`: MAIN exists and ships, ledger explains MAIN's stock, reserved ≤ on hand, on hand ≥ 0, unique code, single fulfillment, stale update throws `DbUpdateConcurrencyException`, inactive almacén ignored by the catalog). Ran twice to rule out order effects.
- `dotnet ef migrations has-pending-model-changes`: no changes.

## Lesson notes
In `learn/04-almacen.md`, part 1: enums as strings, filtered unique indexes, check constraints, `rowversion`, hand-written data migrations, computed properties EF must ignore, aggregates inside a LINQ projection, and the test helper that runs a rolled-back transaction under the retry strategy.
