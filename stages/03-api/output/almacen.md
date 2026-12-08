# API: almacén

Inputs: `../01-spec/output/almacen.md`, `../02-data/output/almacen.md`. Next stage: `04-web`.

All endpoints need the **Admin** role (401 without a token, 403 for customers). Every movement stores the signed-in admin (`CreatedById` from the JWT `sub`).

## Endpoints as built
| Method | Path | Success | Errors |
| --- | --- | --- | --- |
| GET | `/api/warehouses` | 200 `WarehouseDto[]` (shipping almacén first; `skus` with stock, total `onHand`) | |
| POST | `/api/warehouses` `{ code, name }` | 201 | 400 bad code/name, 409 code taken |
| PATCH | `/api/warehouses/{code}` `{ name?, isActive?, isFulfillment? }` | 200 | 404, 409 switching the shipping flag off / deactivating the shipping almacén |
| GET | `/api/inventory?warehouse=&search=&lowStock=&page=&pageSize=` | 200 paged `InventoryRowDto` (onHand, reserved, available, reorderPoint, isLow) | |
| PUT | `/api/inventory/reorder-point` `{ warehouse, sku, reorderPoint }` | 204 | 404 |
| POST | `/api/inventory/movements` `{ warehouse, sku, type, quantity?, countedQuantity?, reason, reference? }` | 201 `MovementDto` | 400 missing/zero/negative quantity or wrong type, 404, 409 not enough available / inactive almacén / counted below reserved / stock changed meanwhile |
| POST | `/api/inventory/transfers` `{ from, to, sku, quantity, reason, reference? }` | 201 `TransferDto { transferId, out, in }` | 400 same almacén, 404, 409 not enough / inactive / stock changed |
| GET | `/api/inventory/movements?warehouse=&sku=&page=&pageSize=` | 200 paged `MovementDto`, newest first, with `createdBy` display name | |

`type` is `receipt` | `issue` | `adjustment` in requests; responses can also show `transferOut`, `transferIn`, `openingBalance`.

## Changes from the spec, and why
- **Added `PUT /api/inventory/reorder-point`.** Rule 10 needs a way to set reorder points, and the spec's table had none. It creates an empty existencia if the variant was never stocked there.
- **PATCH can't switch the shipping flag off, only move it** (decision 2: exactly one). Moving it clears the old one and sets the new one in **one transaction** under the execution strategy, in two statements because the filtered unique index would reject two shippers even for a moment.
- **An adjustment whose count equals on hand is recorded** with quantity 0. A count that confirms the number is still worth having in the ledger.
- Codes are trimmed and uppercased (`" hmo-01 "` → `HMO-01`); lookups ignore case.

## Shared code that changed
- `AccountExceptionHandler` became **`Common/AppExceptionHandler`**, handling an abstract `AppException`. `AccountException` and the new `InventoryException` derive from it, so any feature can throw "409 + message" without touching HTTP.
- **`Common/ClaimsExtensions.User.Id()`** replaces the copied `FindFirstValue(JwtRegisteredClaimNames.Sub)!` in `AuthController` and `AdminUsersController`.

## Tests
`InventoryTests.cs`: 26 tests (with theory cases), one or more per spec rule:
- access: customers 403, anonymous 401;
- rule 1: create/list, code reuse 409, bad input 400 ×4;
- decision 2: exactly one shipping almacén;
- 404s;
- rules 4–5: receipt with who/reference, issue capped by available, adjustment by count, bad movement input 400 ×6, ledger order and filters;
- rule 6: transfer pairs, all-or-nothing on failure, same almacén 400;
- **rule 7: 10 parallel issues of 3 against 10 units.** Only 201 or 409 come back (never 500), at most 3 succeed, and on hand plus the ledger both equal 10 − 3 × successes;
- rule 8: an inactive almacén refuses movements and transfers both ways but keeps its stock listed;
- rule 9: storefront stock sums active almacenes only;
- rule 10: low-stock filter.

Each test makes its own almacenes and a variant on an **inactive** product, so the catalog's counts never change. The fulfillment test puts the flag back on MAIN.

Totals: **76 API tests pass**, three runs in a row. `dotnet build -warnaserror`: 0 warnings. No pending model changes.

## Lesson notes
`learn/04-almacen.md` part 2: switch expressions and `throw` expressions, reusable `Expression<Func<…>>` projections, tuples, exception filters (`when`) and property patterns, one `SaveChanges` = one transaction, abstract base classes, extension methods (and why a missing `using` hides them), and `IAsyncLifetime` in tests.
