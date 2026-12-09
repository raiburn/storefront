# Web: admin products and variants

Spec: `../01-spec/output/admin-catalog.md`. API: `../03-api/output/admin-catalog.md`. Next stage: `05-ship`.

## Screens built (`web/src/admin/`)
- **`/admin/products`** (`ProductsPage.tsx`):
  - category and status `Select`s and a search `Input` (name, slug or SKU), with filters in the URL;
  - a `Table` with product link and slug, category, Active/Inactive `Badge`, variants, price range ("—" when nothing is on sale) and available;
  - a **New product** `Button`, `EmptyState` (no products yet vs. none match), `Pagination`.
- **`/admin/products/new` and `/admin/products/:id`** (`ProductEditorPage.tsx`):
  - Details `Card`: name; slug that follows the name until edited, with the product's address as a hint; description `Textarea`; category `Select`; image URL `Input` with a preview; Active `Switch` (locked with a tooltip until there's an active variant).
  - Save is disabled until something changes. Leaving with unsaved changes asks first (`beforeunload`). A 409 for a stale version shows a **Reload** button.
  - Variants `Card`: a `Table` of SKU (with a Retired `Badge`), name, price, and available. Available links to `/admin/inventory?sku=…`.
  - An add/edit `Dialog`: SKU uppercased as you type and locked with a hint once used; name; price; Active `Switch`.
- **`/admin/categories`** (`CategoriesPage.tsx`):
  - an add form that previews the slug;
  - a `Table` with rename (`Dialog`, name and slug) and delete (`Dialog`; disabled while the category has products).
- **Inventory screen**: starts filtered by `?sku=`.
- **AppBar admin menu**: "Admin: products", "Admin: categories".
- `catalogApi.ts`: types mirroring `AdminCatalogDtos.cs`, a `slugify` with the same rule as the API, and `fieldErrors` (maps both `Slug` and `slug` keys to `slug`).

## Stylhero gaps
- Still no icon slot on `Button`, and no `DescriptionList` (both noted in admin orders).
- **No router-aware "unsaved changes" guard:** the app uses `BrowserRouter`, so React Router's `useBlocker` isn't available. Only closing or reloading the tab is guarded, not in-app navigation.

## Browser check (real API, local, admin)
1. The list showed the 5 seed products, with the inactive vest.
2. New product "Cinturón Añil Belt" got the slug `cinturon-anil-belt`. It started inactive, with the Active switch locked.
3. Adding variant `bag-tote-olv` (taken): the SKU was uppercased, and the API's unique index answered "That SKU is already used by another variant." `BLT-ANL-M` at $35 was added, and the switch unlocked.
4. Activated and saved: `/products/cinturon-anil-belt` showed in the shop as out of stock.
5. The variant's available link opened the inventory screen filtered to `BLT-ANL-M`.
6. Retiring the variant showed the Retired badge, and the shop page said "This product isn't available."
7. The categories page showed delete disabled for categories with products.

Fixed after looking: the Variants card sat beside Details and was too narrow; the SKU wrapped over 3 lines and the table scrolled sideways. The cards now stack, and SKUs don't wrap.

Not checked:
- phone width;
- the stale-version Reload in two real tabs (covered by an API test and a Vitest test).

Follow-up idea: a product can be Active with every variant retired. The shop hides it correctly, but the admin list shows "Active". A "Nothing on sale" badge would make that clearer.

## Checks
`npm run typecheck`, `npm test` (68, 11 new in `admin/catalog.test.tsx`), `npm run lint`, `npm run build`: pass.
