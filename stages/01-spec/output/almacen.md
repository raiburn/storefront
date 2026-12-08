# Spec: Almacén (warehouses and inventory)

Status: **approved 2026-12-07**, waiting on the accounts feature (decision 3).

## Goal
Staff can keep stock in several almacenes, record every entrada, salida, ajuste and traspaso, and see what's low. The storefront shows a variant as available when any active almacén has it. Today stock is one number on the variant, with no history of why it changed.

## Rules (each becomes a test)
1. An almacén has a unique code (`MAIN`, `HMO-01`), a name and an active flag. A code can't be reused.
2. Stock is kept per variant per almacén: *on hand*, *reserved*, and *available = on hand − reserved*.
3. On hand and reserved can never go below zero, and reserved can never exceed on hand. The database enforces this too (check constraints).
4. Every change to on hand is a movement row: type, quantity, almacén, variant, reason, reference (e.g. a purchase order number), who and when. Movements are never edited or deleted; a mistake is fixed with an ajuste.
5. **Entrada** adds units. **Salida** removes units and fails with 409 if it would take more than is available. **Ajuste** sets on hand to a counted number and records the difference (a physical count).
6. **Traspaso** moves units from one almacén to another as two movements in one transaction: both happen or neither does. It fails with 409 if the source lacks available units, and 400 if source and destination are the same.
7. Two requests changing the same stock at the same moment can't both succeed on stale numbers (optimistic concurrency with `rowversion`; the loser gets 409 and can retry).
8. Inactive almacenes keep their history but can't receive movements, and their stock doesn't count for the storefront.
9. The storefront's "in stock" and the per-variant stock number become the sum of *available* across active almacenes. The catalog API keeps its current response shape. *(Changed by the cart spec, decision 3, on 2026-12-08: the storefront counts the fulfillment almacén only.)*
10. Each existencia can have a reorder point; the inventory list can filter to items at or below it ("low stock").

## Data
- `Warehouse` (Id, Code unique, Name, IsActive).
- `InventoryLevel` (WarehouseId + VariantId unique, OnHand, Reserved, ReorderPoint, RowVersion).
- `StockMovement` (Id, WarehouseId, VariantId, Type, Quantity signed, OnHandAfter, Reason, Reference, CreatedAt, CreatedBy, TransferId to pair the two sides of a traspaso).
- **Migration of existing data:** create almacén `MAIN`, copy each variant's current `Stock` into an `InventoryLevel` there plus an initial "Opening balance" movement, then drop `ProductVariant.Stock`.

## API (admin; locked down once auth exists)
| Method | Path | |
| --- | --- | --- |
| GET | `/api/warehouses` | List, with total units per almacén |
| POST | `/api/warehouses` | Create (400 bad input, 409 code taken) |
| PATCH | `/api/warehouses/{code}` | Rename, activate or deactivate |
| GET | `/api/inventory?warehouse=&search=&lowStock=&page=` | Existencias with SKU, product, on hand, reserved, available, reorder point |
| POST | `/api/inventory/movements` | `{ warehouse, sku, type: receipt\|issue\|adjustment, quantity \| countedQuantity, reason, reference }` |
| POST | `/api/inventory/transfers` | `{ from, to, sku, quantity, reason }` |
| GET | `/api/inventory/movements?warehouse=&sku=&page=` | The ledger, newest first |

## Screens (Stylhero)
- **Almacenes**: `Table` of almacenes, `Dialog` with `Input`s to create, `Switch` to activate.
- **Inventario**: `DataGrid` (or `Table`) of existencias with `Select` for almacén, search `Input`, "Low stock" `Checkbox`, `Badge tone="warning"` on low rows; row action opens a `Drawer` with the movement form (`Select` type, `NumberInput`, `Input` reason).
- **Traspaso**: `Dialog` with from/to `Select`s and `NumberInput`.
- **Movimientos**: `Table` of the ledger with `Pagination`; `Timeline` on the variant drawer.

## Out of scope
Purchase orders, suppliers, lot/serial numbers, costs and valuation (average cost), locations inside an almacén (aisles, bins), reservations from checkout (comes with the checkout feature, using `Reserved`).

## Open questions (recommended answer first)
1. **Language on screen.** The admin screens in Spanish (*Almacenes, Existencias, Entrada…*) and the code in English? Or everything in English? → *Recommend: code in English, admin UI in English too for the US-facing portfolio, with the Spanish words in the glossary.*
2. **Which almacén ships an online order** (for checkout later)? → *Recommend: one almacén marked as "fulfillment" ships everything; splitting orders across almacenes is out of scope.*
3. **Who did it** (`CreatedBy`) before auth exists? → *Recommend: a fixed "system" value now, the signed-in admin once auth lands.*
4. **Ajuste input**: counted quantity ("there are 7") or difference ("−2")? → *Recommend: counted quantity, like a physical count; the API computes the difference.*

## C#/.NET this teaches
Enums stored as strings, value conversions, composite unique indexes, check constraints, a data migration written by hand in a migration, transactions with `CreateExecutionStrategy`, optimistic concurrency with `[Timestamp]`/`rowversion` and `DbUpdateConcurrencyException`, `switch` expressions with pattern matching, custom exceptions mapped to HTTP status codes.

## Decisions
Answered by Oscar on 2026-12-07:
1. **English** admin screens; the Spanish words stay in the glossary.
2. **One fulfillment almacén** ships online orders (a flag on `Warehouse`, exactly one can have it).
3. **Build accounts first.** Movements record the signed-in admin's user id (`CreatedById`), and every almacén endpoint requires the Admin role. So this feature starts after `accounts`.
4. **Ajuste takes the counted total**; the API computes and stores the difference.
