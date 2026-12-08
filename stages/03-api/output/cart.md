# API: cart

Inputs: `../01-spec/output/cart.md`, `../02-data/output/cart.md`. Next stage: `04-web`.

The cart endpoints are open to everyone (`[AllowAnonymous]`):
- **Signed-in customers** are found by their token. If a token is sent but isn't valid (for example expired), the answer is **401**, so the web app refreshes, instead of quietly showing an empty guest cart.
- **Guests** are found by the `sf_cart` cookie: HttpOnly, Secure, SameSite=Strict, `Path=/api`, 30 days. It's written on the first add and deleted when the guest signs in.

## Endpoints as built
| Method | Path | Body | Success | Errors |
| --- | --- | --- | --- | --- |
| GET | `/api/cart` | | `CartDto` (an empty cart creates nothing) | 401 bad token |
| POST | `/api/cart/items` | `{ sku, quantity = 1 }` | `CartDto` (+ guest cookie on the first add) | 400 quantity outside 1–10, 404 unknown or not for sale, 409 line would pass 10 / not enough available |
| PUT | `/api/cart/items/{sku}` | `{ quantity }` (0 removes) | `CartDto` | 400, 404 not in cart, 409 more than available / product discontinued |
| DELETE | `/api/cart/items/{sku}` | | `CartDto` (idempotent) | |
| DELETE | `/api/cart` | | empty `CartDto` | |
| POST | `/api/auth/login`, `/api/auth/register` | (unchanged) | also merge the guest cart, delete `sf_cart`, and add `cartNotes` to the response if a line was capped or dropped | |

`CartDto`: `items[]` (`sku, productName, productSlug, variantName, imageUrl, unitPrice, quantity, lineTotal, available, problem, previousPrice`), `itemCount`, `subtotal`, `hasProblems`. `problem` is `unavailable` / `outOfStock` / `notEnoughStock` or null.

## Changes from the spec, and why
- **The SKU is the line's id in the URL** (`/items/{sku}`), as sketched. The 200 responses return the whole cart (not 201), since adding updates a resource that already exists (the cart).
- **Lowering a quantity is always allowed**, even when stock dropped below it. That's how a shopper fixes a `notEnoughStock` line. Raising it checks stock.
- **Re-adding a variant refreshes its "price when added"**: adding again means the shopper saw today's price, so the price-changed note goes away.
- **Merge notes** ride on the sign-in response as `cartNotes` (a new optional field on `AuthResponse`). Example: "SHT-FLN-M-RED: kept 10 of the 12 from both carts (10 is the most per line)."
- **Catalog**: "in stock" and variant stock now count only the fulfillment almacén (decision 3).

## Tests
- `CartTests.cs`: 20 HTTP tests covering:
  - the empty guest cart and the cookie's flags;
  - one line per variant and the 1–10 limits;
  - stock limits, and that adding doesn't reserve;
  - only variants for sale can be added;
  - set, remove (idempotent) and clear;
  - a made-up cookie, and a guest cookie that tries to open a customer's cart;
  - the cart following a customer to another device;
  - a bad token getting a 401;
  - merge on login with a cap note, and merge on register.
- `CartServiceTests.cs`: 6 service tests in rolled-back transactions. They cover exact decimal subtotal, not-enough / sold-out / discontinued flags left out of the subtotal, reserved units not available, price-changed notes, and stock outside the shipping almacén not counting.
- `InventoryDataTests.Storefront_stock_counts_only_the_almacen_that_ships` replaces the old almacén rule-9 test, which copied the query instead of calling the catalog.

Totals: **106 API tests pass**, two runs in a row. Web: 29 pass (unchanged). Build with `-warnaserror`: clean. No pending model changes.

## Lesson notes
`learn/05-cart.md` part 2:
- the cart owner chosen with property patterns;
- a switch over a tuple;
- relational and `or` patterns;
- `with` on records;
- record equality and its list gotcha;
- a `const` in attributes;
- `ExecuteDeleteAsync`;
- re-runnable work inside the execution strategy;
- `[AllowAnonymous]` with an optional token.
