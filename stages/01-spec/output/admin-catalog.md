# Spec: Admin products and variants

Status: **approved 2026-12-09**.

## Goal
An admin manages the catalog from the app instead of the seed file: create and edit products (name, slug, description, category, image, active), add and edit their variants (SKU, name, price), and retire what isn't sold any more without losing history. Today the catalog only changes through `SeedData` or by hand in SQL. Stock stays where it is: variants get stock through the almacén screen (receipts), which is linked from here.

## Rules (each becomes a test)
1. Every `/api/admin/products` and `/api/admin/categories` endpoint needs the `Admin` role: 401 signed out, 403 for a customer.
2. The admin list shows **all** products, including inactive ones and ones with no variants (the shop hides both). It filters by category, by status (active / inactive), and by a search on name, slug or a variant's SKU. It's paged, newest first.
3. Creating a product needs a name, a category, and a slug. The slug is filled from the name when left blank (`"Canvas Work Jacket"` → `canvas-work-jacket`) and must be lowercase letters, digits and dashes. A slug that's already taken is a 409.
4. A new product starts **inactive** (see question 2), so a half-made product never shows in the shop. Activating one with no active variant is a 409: the shop would show a product you can't buy.
5. A variant needs a SKU (uppercase letters, digits and dashes, unique across all variants: 409), a name, and a price ≥ 0 with at most 2 decimals.
6. **A SKU can't change once it's in use** (see question 3): it has a stock movement or an order line. Before that, it can be corrected.
7. Changing a price affects only what's bought from then on. Past orders keep their snapshot (already true), and carts show the change the way they do today (`previousPrice`).
8. **Nothing is hard-deleted** (see question 1). A product is retired by deactivating it; a variant by deactivating it (new `ProductVariant.IsActive`). An inactive variant isn't shown or sold, and in a cart it becomes an `unavailable` line, the same as an inactive product's variant today.
9. Deactivating a variant with stock still reserved for unshipped orders is allowed; those orders still ship (shipping doesn't check `IsActive`).
10. Two admins editing the same product: the second save, based on an old version, is a 409 instead of silently overwriting the first (see question 4).
11. Categories: an admin can create and rename one (unique slug, like products). A category with products can't be deleted (409); an empty one can.
12. Every change is checked the same way the database checks it: lengths, unique slug and SKU, price ≥ 0. A race that slips past the code's check still ends as a 409, not a 500, because the database's unique index decides.

## Data
- **`ProductVariant`**: add `IsActive` (default true; existing rows become true), `CreatedAt`, and `RowVersion`.
- **`Product`**: add `UpdatedAt` and `RowVersion`.
- A check constraint for the slug format on products and categories, and for the SKU format on variants, so bad data can't come in through SQL either. Existing seed slugs and SKUs already match; the migration checks that before adding them.
- No new tables. No existing data moves beyond the default `IsActive = 1`.
- The shop's queries (`CatalogService`, `CartService`) start filtering inactive variants as well as inactive products.

## API
| Method | Path | |
| --- | --- | --- |
| GET | `/api/admin/products?category=&status=&q=&page=&pageSize=` | paged: name, slug, category, active, variant count, price range, available in the fulfillment almacén |
| GET | `/api/admin/products/{id}` | the product with **all** variants (active or not), each with its available stock and `skuLocked`; `version` |
| POST | `/api/admin/products` | `{ name, slug?, description, categoryId, imageUrl? }` → 201 with `Location`; 400; 409 slug taken |
| PUT | `/api/admin/products/{id}` | the same fields + `isActive` + `version` → the product; 400; 404; 409 slug taken / no active variant / stale version |
| POST | `/api/admin/products/{id}/variants` | `{ sku, name, price }` → 201; 409 SKU taken |
| PUT | `/api/admin/products/{id}/variants/{variantId}` | `{ sku, name, price, isActive, version }` → the variant; 409 SKU locked / taken / stale |
| GET / POST / PUT / DELETE | `/api/admin/categories[/{id}]` | list with product counts; create; rename; delete if empty (409 otherwise) |

Ids, not slugs, in admin URLs, because the slug itself can be edited.

## Screens (Stylhero)
- **Admin products `/admin/products`**: category and status `Select`s, a search `Input`, and a `Table` (name links to the editor, category, status `Badge`, variants, price range, available). A **New product** `Button`. Filters in the URL, like admin orders.
- **Product editor `/admin/products/new` and `/admin/products/:id`**:
  - a details `Card`: `Input`s for name and slug (the slug follows the name until edited by hand), a `Textarea` for the description, a category `Select`, an image URL `Input` with a small preview, and an Active `Switch`;
  - a variants `Card`: a `Table` of SKU, name, price, available (links to the almacén screen filtered by that SKU), and active; each row edits in a `Dialog`, plus an **Add variant** `Button`;
  - save with `loading`, validation errors on their fields, a `Toast` on success, an `Alert` on 409 (with "Reload" for a stale version).
- **Categories `/admin/categories`**: a small `Table` with rename and delete in `Dialog`s, and a create form.
- **AppBar admin menu**: "Admin: products", "Admin: categories".

## Out of scope
Image upload (S3) and several images per product, variant options as structured attributes (size × color generating variants), bulk import/export (CSV), price history and scheduled prices, sale prices, SEO fields, product reordering, and setting stock from the product editor (stock stays in almacén receipts, with their ledger).

## Open questions (recommended answer first)
1. **Deleting.**
   - *Recommended:* **never hard-delete; deactivate.** Variants have ledger movements (deleting them is blocked by the database already) and order lines, and a deactivated product keeps its history and can come back.
   - *Alternative:* allow a real delete for a product or variant that was never stocked or sold, and deactivate otherwise. More code paths, for little gain.
2. **New products start…**
   - *Recommended:* **inactive**, and can only be activated with at least one active variant. A half-made product never reaches the shop.
   - *Alternative:* active right away, and the shop keeps hiding products without variants as today.
3. **Changing a SKU.**
   - *Recommended:* **locked once used** (a stock movement or an order line). The ledger and orders refer to it, and the almacén staff look products up by it. Before that, typos can be fixed.
   - *Alternatives:* never editable (a typo means a new variant), or always editable.
4. **Two admins editing at once.**
   - *Recommended:* **optimistic concurrency with a `version`** (the row's `rowversion`, sent to the page and back on save). A stale save is a 409 with "someone changed this; reload".
   - *Alternative:* last write wins. Simpler, and with one or two admins it may never matter, but it would lose an edit silently.
5. **Images.**
   - *Recommended:* **an image URL field** for now (with a preview), as the seed data does today. Upload to S3 comes with the deploy work.
   - *Alternative:* upload now, stored on local disk in development and S3 in AWS. It doesn't fit Lambda until S3 is set up.

## C#/.NET this teaches
- `rowversion` sent to the client and back as a concurrency token (base64 in JSON, `OriginalValue` in EF) instead of only between two server requests.
- `PUT` vs `POST` semantics, `CreatedAtAction` again, and why admin URLs use ids.
- Validation in three layers: data annotations (`[RegularExpression]`), service rules, and database constraints; mapping a unique-index violation to 409.
- Generating slugs: `string.Normalize(NormalizationForm.FormD)` to strip accents ("Camisa Añil" → `camisa-anil`), regexes with `[GeneratedRegex]`.
- Global query filters (`HasQueryFilter`), and why we *don't* use one here: admins must see inactive rows.
- Checking "is it in use" with `Any()` subqueries that become `EXISTS` in SQL.
- A React form that follows another field until edited (slug from name), and a dirty-form guard.

## Decisions
Answered by Oscar on 2026-12-09:
1. **Deactivate only**; nothing is hard-deleted.
2. **New products start inactive**, and can only be activated with at least one active variant.
3. **A SKU locks once used** (a stock movement or an order line).
4. **Version check**: a stale save is a 409.
5. **An image URL field** for now; upload comes with the deploy work.
