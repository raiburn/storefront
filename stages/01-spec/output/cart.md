# Spec: Cart

Status: **approved 2026-12-08**.

## Goal
Shoppers can put variants in a cart, change quantities, remove lines and see a subtotal, whether they are signed in or not. When a guest signs in, their cart isn't lost. The cart lives in SQL Server, so the API stays stateless on Lambda and the cart follows a signed-in customer across devices. Checkout (the next feature) turns a cart into an order and reserves stock.

## Rules (each becomes a test)
1. Anyone can add a variant to a cart: no account needed (see question 1). A guest's cart is identified by a random id in an `HttpOnly`, `Secure`, `SameSite=Strict` cookie (`sf_cart`, 30 days). A signed-in customer's cart is tied to their user id.
2. Adding a variant already in the cart adds to that line's quantity; it never makes a second line.
3. A line's quantity is 1 to **10**. Setting it to 0 removes the line. Anything outside that range is a 400.
4. You can't add more than is **available** to ship (see question 3): asking for 5 when 3 are available is a 409 that says how many are available. Adding to the cart **does not reserve** stock; reserving happens at checkout.
5. Only active variants of active products can be added (404 otherwise).
6. Reading the cart re-checks every line against today's data. A line whose product became inactive, or whose variant ran out, stays in the cart but is flagged (`unavailable`, `outOfStock`, `notEnoughStock` with the number available) and left out of the subtotal. The shopper decides what to do with it.
7. Prices are always the **current** variant price (see question 4). If the price changed since the line was added, the line says so (`priceChanged`, with the old price).
8. The subtotal is the sum of quantity × current price over lines without problems, computed on the server in `decimal`. The web app never does money math.
9. When a guest signs in or registers, the guest cart is **merged** into their account cart (see question 2), and the guest cookie is cleared. The merge runs in one transaction.
10. A customer only ever sees and changes their own cart. A guest cookie that doesn't match a cart gets a fresh empty cart, not an error.
11. Clearing the cart removes all lines.

## Data
- **`Cart`**: Id (`Guid`, the value in the guest cookie), UserId (nullable; filtered unique index where not null, so one cart per customer), CreatedAt, UpdatedAt.
- **`CartItem`**: CartId + VariantId as a **composite primary key** (that's rule 2 in the database), Quantity (check constraint 1–10), UnitPriceWhenAdded (`decimal(10,2)`, for the price-changed notice), AddedAt.
- Deleting a cart deletes its items. Deleting a variant deletes its cart lines (carts aren't history; orders will be).
- No existing data moves.
- Old guest carts (no activity for 30 days) are left in the table for now; a cleanup job comes with the deploy feature (EventBridge schedule on Lambda).

## API
| Method | Path | Auth | |
| --- | --- | --- | --- |
| GET | `/api/cart` | guest cookie or token | `CartDto { items[], itemCount, subtotal, hasProblems }`; creates nothing until the first add |
| POST | `/api/cart/items` | guest cookie or token | `{ sku, quantity }` → the cart; 400 bad quantity, 404 unknown/inactive, 409 not enough available |
| PUT | `/api/cart/items/{sku}` | guest cookie or token | `{ quantity }`; 0 removes; same errors |
| DELETE | `/api/cart/items/{sku}` | guest cookie or token | → the cart; removing a line that isn't there is fine (idempotent) |
| DELETE | `/api/cart` | guest cookie or token | clear → the cart |
| (changed) | `POST /api/auth/login`, `/register` | | also merge the guest cart and clear `sf_cart` |

Each line in `CartDto`: sku, productName, productSlug, variantName, imageUrl, unitPrice, quantity, lineTotal, available, `problem` (null / `unavailable` / `outOfStock` / `notEnoughStock`), `previousPrice` (null unless it changed).

Every endpoint returns the whole cart, so the web app never has to guess the new state.

## Screens (Stylhero)
- **Product page**: an **Add to cart** `Button` (with `loading`) under the variant picker, a `NumberInput` for quantity (1 to min(10, available)), and a toast on success with a "View cart" action. Disabled when the chosen variant is out of stock.
- **AppBar**: a cart `IconButton` with a `Badge` showing the item count, linking to `/cart`.
- **Cart page `/cart`**: one row per line, each showing:
  - image, product · variant, and unit price;
  - a `NumberInput` for quantity;
  - a remove `IconButton`;
  - the line total;
  - an `Alert` or `Badge` for a problem, or a muted price-changed note.

  Below the lines: the subtotal, a "Checkout" `Button` (disabled with a hint until checkout exists), and an `EmptyState` with "Continue shopping" when the cart is empty.

## Out of scope
Checkout, orders and stock reservation (next feature), coupons and promotions, shipping and taxes, saved-for-later and wishlists, the cart cleanup job, and changing the variant of an existing line (remove and re-add instead).

## Open questions (recommended answer first)
1. **Guest carts.** Do guests get a cart?
   - *Recommended:* server-side guest carts identified by an HttpOnly cookie. This is what real stores do, it matches the refresh-cookie design, and it works across tabs.
   - *Alternative:* carts only after sign-in.
2. **Merging on sign-in**, when the guest cart and the account cart both have lines.
   - *Recommended:* combine them. The same SKU adds its quantities, capped at 10 and at what's available, and the cap is reported.
   - *Alternatives:* the guest cart replaces the account cart, or the account cart wins and the guest lines are dropped.
3. **Which stock counts for the storefront.** Today the catalog sums available units over **all active almacenes**. But the almacén decision says only **one almacén ships online orders**, so a shopper could add units that can't be shipped.
   - *Recommended:* the storefront (catalog and cart) counts only the **fulfillment almacén**. Checkout reserves from there too.
   - *Alternative:* keep the sum over all active almacenes and ship from several (splitting orders is out of scope today).
4. **Prices.**
   - *Recommended:* always the current price, with a "price changed" note on the line.
   - *Alternative:* lock the price when the item is added.

## C#/.NET this teaches
- Composite primary keys (`HasKey(i => new { i.CartId, i.VariantId })`).
- Filtered unique indexes on a nullable column.
- Reading and writing cookies in ASP.NET Core.
- A scoped "current cart" service built on `IHttpContextAccessor`, so controllers stay small.
- `decimal` arithmetic and rounding.
- Upserts ("add or increase") with EF Core.
- Merging two carts in a transaction.
- `ExecuteDeleteAsync`.
- `[FromRoute]` binding of a SKU.
- Records with computed members.

## Changes to earlier specs
- **Almacén rule 9** said the storefront counts available units summed over all active almacenes. Decision 3 below replaces that: the storefront (catalog and cart) counts the **fulfillment almacén** only. The catalog's response shape stays the same; the number changes when stock sits elsewhere. The almacén test `Storefront_stock_is_available_units_across_active_almacenes` changes with it.

## Decisions
Answered by Oscar on 2026-12-08:
1. **Guest carts via an HttpOnly cookie**, stored in SQL Server, merged into the account on sign-in.
2. **Merge by combining**: the same SKU adds quantities, capped at 10 and at what's available; the cart reports any cap.
3. **Fulfillment almacén only** for storefront stock: the catalog, the cart, and (later) checkout reservations.
4. **Current price with a notice** when it changed since the line was added.

