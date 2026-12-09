# API: admin products and variants

Spec: `../01-spec/output/admin-catalog.md`. Data: `../02-data/output/admin-catalog.md`. Next stage: `04-web`.

## Endpoints as built
`Controllers/AdminCatalogController.cs` (`AdminProductsController`, `AdminCategoriesController`), both `[Authorize(Roles = Admin)]`. Logic in `Catalog/AdminCatalogService.cs`, DTOs in `Catalog/AdminCatalogDtos.cs`.

| Method | Path | Result |
| --- | --- | --- |
| GET | `/api/admin/products?categoryId=&status=active\|inactive&q=&page=&pageSize=` | paged `AdminProductSummaryDto` |
| GET | `/api/admin/products/{id}` | `AdminProductDto` (all variants, with `available`, `skuLocked`, `version`); 404 |
| POST | `/api/admin/products` | 201 + Location, inactive; 400 (bad slug, unknown category); 409 slug taken |
| PUT | `/api/admin/products/{id}` | 200; 400 bad version; 404; 409 slug taken / no active variant / stale version |
| POST | `/api/admin/products/{id}/variants` | 201, returns the whole product; 400 SKU format, price < 0 or > 2 decimals; 404; 409 SKU taken |
| PUT | `/api/admin/products/{id}/variants/{variantId}` | 200, the whole product; 404 if the variant isn't that product's; 409 SKU locked / taken / stale |
| GET / POST / PUT / DELETE | `/api/admin/categories[/{id}]` | list with counts; 201; 200; 204, 409 while it has products, 404 |

The shop changed too: inactive variants are hidden from the product list, product page, price range, price sort and "in stock". A product with no active variant is a 404. In carts, an inactive variant is an `unavailable` line and can't be added.

## Changes from the spec, and why
- **Variant endpoints return the whole product**, not just the variant. The editor refreshes its table from one response.
- **The category filter is `categoryId`**, not the slug: admin URLs use ids throughout.
- **SKUs typed in lowercase are stored in uppercase**, instead of being refused. Slugs are not lowercased for you: a slug you type must already be well formed, and a blank one is generated.

## Found while testing
A `[FromQuery] AdminProductQuery q` parameter silently ignored `?q=`. Model binding took the `q` key as the object's prefix and looked for `q.Q`. The parameter is now named `query`, with a comment.

## Tests
`AdminCatalogTests`: 13 tests covering rules 1–12, including the two-admin slug race (`Task.WhenAll`; 3 runs green). `CatalogDataTests`: 11. Whole suite: **175 pass** (150 before).

## Lesson notes
For `learn/08-admin-catalog.md`: a rowversion as a client token (`OriginalValue`); PUT vs POST, `CreatedAtAction`, `Created`, 204; route constraints `{id:int}`; validation in three layers; mapping the violated index name to a message; Unicode normalization for slugs; `[GeneratedRegex]`; `EXISTS` via `Any()`; `(decimal?)` to make `MIN` over nothing give null; the `[FromQuery]` prefix trap.
