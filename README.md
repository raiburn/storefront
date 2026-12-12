# Storefront

A full stack online store: an **ASP.NET Core** Web API on **SQL Server** with **Entity Framework Core**, and a React + TypeScript storefront.

## What works today

- **Catalog API**: categories, and products with search (name and description), category and price filters, in-stock filter, sorting and paging. Each product has variants (size, color) with their own price; stock shown to shoppers is the available units in the almacén that ships online orders.
- **Database**: EF Core migrations (including a hand-written data migration), unique slugs and SKUs, and check constraints so price and stock can't go negative.
- **Tests**: xUnit integration tests run the real API against a real SQL Server started in Docker (Testcontainers), not an in-memory fake.
- **Accounts**: sign up and sign in with ASP.NET Core Identity on SQL Server; 15-minute JWT access tokens plus 14-day refresh tokens in an HttpOnly cookie, stored hashed and rotated on every use, with replay detection; lockout after 5 failed attempts; Customer and Admin roles; admin user management. The first admin comes from configuration (`seed-admin`).
- **Almacén (inventory)**: several warehouses with one that ships online orders; stock per variant per almacén (on hand, reserved, available, reorder point); receipts, issues, physical-count adjustments and transfers, each written to an insert-only ledger with the admin who did it. Optimistic concurrency (`rowversion`) so two people can't oversell the same units; lost races get a 409, never a wrong number.
- **Cart**: guest carts (HttpOnly cookie) and customer carts in SQL Server; signing in merges the guest cart into the account in one transaction, capping lines at 10 and at stock. Every read re-checks today's price and stock and flags lines that are discontinued, sold out or short; the subtotal is decimal math on the server.
- **Checkout and orders**: signed-in customers place an order with a shipping address and pay through **Stripe** (the Payment Element in the page, so card numbers never reach our server; 3-D Secure supported, and the charge is confirmed on the server inside the order's transaction). Without Stripe keys, a fake gateway answers to Stripe's test payment methods, which is what tests and CI use. One transaction reserves stock in the shipping almacén with conditional updates (two shoppers can't get the last unit), saves the order with a copy of what was bought, charges and empties the cart; any failure undoes it all and refunds. Idempotency keys make retries safe. Order numbers (`SF-100001`) come from a SQL Server sequence. Customers see their order history and can cancel an unshipped order, which releases the stock and refunds. Flat $5 shipping, free from $75.
- **Admin catalog**: admins create and edit products (slug made from the name, accents stripped), variants (SKU, name, price) and categories. Nothing is deleted: products and variants are retired, and the shop and carts treat a retired variant as unavailable. New products start hidden and need an active variant to go live. A SKU can be corrected until it has stock movements or orders. Edits carry the row's `rowversion`, so a second admin saving an old copy gets a 409 instead of overwriting. Formats and uniqueness are enforced by the database too, so even a race ends as a 409.
- **Admin orders**: admins list every customer's orders (filter by status, search by number or email) and ship one: in one transaction each line's reservation becomes an `Issue` movement in the ledger (on hand and reserved drop together, with the order number as reference and the admin as author), with optional carrier and tracking shown to the customer. The store can cancel a paid order with a reason. A customer cancelling while an admin ships can't both win: the order's `rowversion` makes one a 409, and the stock stays consistent.
- **Storefront (web/)**: React + TypeScript + Vite with the [Stylhero](https://github.com/raiburn/stylhero) design system: catalog with search, filters, sorting and paging, product pages with a variant picker and add to cart, a cart page, checkout, order history and order detail with cancel, sign in, create account, an admin users screen, and an admin inventory screen (stock with low-stock filter, almacenes, movement ledger, a movement drawer and a transfer dialog), with React Router. Vitest + Testing Library tests.
- **Azure, $0 a month**: App Service (F1) runs the API and serves the React build from one origin, on an Azure SQL Database free-offer database that pauses when idle. No passwords anywhere: the app reaches SQL and Key Vault with its managed identity, and GitHub deploys with OIDC. Infrastructure is Bicep (`deploy/azure/`). Each merge to `main` migrates the database with an EF migration bundle, deploys and smoke-tests. See `references/azure.md`.
- **CI**: GitHub Actions builds with warnings as errors, runs the API and web tests, fails if the model changed without a migration, and compiles the Bicep. After CI passes on `main`, the Deploy workflow ships to Azure.

## Roadmap

- [x] Accounts: sign up, sign in, JWT + rotating refresh tokens, customer and admin roles
- [x] Almacén: warehouses, stock per warehouse, movements and transfers
- [x] Cart (guest and signed in)
- [x] Checkout and orders, with stock reserved in a transaction
- [x] Admin: orders (list, ship with the stock issued in the ledger, cancel for the store)
- [x] Admin: products, variants and categories (retire instead of delete, SKU locks once used, version-checked edits)
- [x] Storefront screens for cart, checkout and order history
- [x] Stripe payments (Payment Element, 3-D Secure, refunds; fake gateway for tests and CI)
- [x] Stripe webhooks: signed and handled once; refunds made in Stripe cancel the order, disputes block shipping, orphan charges are recorded
- [x] Background jobs: old guest carts deleted, orphan charges refunded after 15 minutes; a `BackgroundService` with an SQL Server lock against double runs
- [x] Output caching on the catalog (60 s, evicted by admin edits) and rate limits on sign-in, sign-up and checkout (429 with `Retry-After`)
- [ ] Deploy to Azure (App Service, Azure SQL free offer, Key Vault, managed identity, GitHub OIDC, Bicep): built, live once `deploy/azure/setup.sh` has run

## Run it locally

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Docker.

```sh
cp .env.example .env                      # then set MSSQL_SA_PASSWORD
docker compose up -d --wait               # SQL Server on 127.0.0.1:1433
dotnet user-secrets set "ConnectionStrings:Store" \
  "Server=127.0.0.1,1433;Database=Storefront;User Id=sa;Password=<the same password>;TrustServerCertificate=True" \
  -p src/Storefront.Api
dotnet user-secrets set "Jwt:SigningKey" "<48+ random characters>" -p src/Storefront.Api
dotnet user-secrets set "Admin:Email" "admin@storefront.local" -p src/Storefront.Api
dotnet user-secrets set "Admin:Password" "<a password>" -p src/Storefront.Api
# optional: real Stripe in test mode (without these, checkout uses the fake gateway's test outcomes)
dotnet user-secrets set "Payments:Provider" "Stripe" -p src/Storefront.Api
dotnet user-secrets set "Payments:Stripe:SecretKey" "sk_test_..." -p src/Storefront.Api
dotnet user-secrets set "Payments:Stripe:PublishableKey" "pk_test_..." -p src/Storefront.Api
dotnet run --project src/Storefront.Api   # applies migrations, loads a sample catalog and creates the admin
```

In another terminal, the storefront (it proxies `/api` to the API on port 5080):

```sh
cd web && npm install && npm run dev       # http://localhost:5173
```

Run the API with `--urls http://localhost:5080` for the proxy to find it. Then try `GET /api/products?search=canvas&sort=priceAsc` or `GET /api/products/flannel-shirt`. The OpenAPI document is at `/openapi/v1.json`.

## Tests

```sh
dotnet test                 # starts its own SQL Server container; Docker must be running
cd web && npm test          # Vitest
```

## API

| Method | Path | |
| --- | --- | --- |
| GET | `/api/categories` | Categories with their number of active products |
| GET | `/api/products` | `search`, `category`, `minPrice`, `maxPrice`, `inStockOnly`, `sort` (`newest`, `priceAsc`, `priceDesc`, `name`), `page`, `pageSize` (max 100) |
| GET | `/api/products/{slug}` | One product with its variants, cheapest first; 404 if missing or inactive |
| POST | `/api/auth/register` | `{ email, password, displayName }` → 201, access token + refresh cookie |
| POST | `/api/auth/login` | `{ email, password }` → access token + refresh cookie |
| POST | `/api/auth/refresh` | Rotates the refresh cookie, returns a new access token |
| POST | `/api/auth/logout` | Revokes the refresh token → 204 |
| GET | `/api/auth/me` | The signed-in user (Bearer token) |
| GET | `/api/admin/users` | Admin: `search`, `page`, `pageSize` |
| PUT / DELETE | `/api/admin/users/{id}/roles/admin` | Admin: grant / remove Admin |
| GET | `/api/warehouses` | Admin: almacenes with units on hand |
| POST | `/api/warehouses` | Admin: `{ code, name }` → 201; 409 if the code is taken |
| PATCH | `/api/warehouses/{code}` | Admin: `{ name?, isActive?, isFulfillment? }`; the shipping flag moves, never switches off |
| GET | `/api/inventory` | Admin: `warehouse`, `search`, `lowStock`, `page`, `pageSize` (max 200) |
| PUT | `/api/inventory/reorder-point` | Admin: `{ warehouse, sku, reorderPoint }` → 204 |
| POST | `/api/inventory/movements` | Admin: `{ warehouse, sku, type: receipt \| issue \| adjustment, quantity \| countedQuantity, reason, reference? }` → 201; 409 if not enough available |
| POST | `/api/inventory/transfers` | Admin: `{ from, to, sku, quantity, reason }` → 201 with both sides |
| GET | `/api/inventory/movements` | Admin: the ledger, newest first: `warehouse`, `sku`, `reference` (e.g. an order number), `page`, `pageSize` |
| GET | `/api/cart` | The shopper's cart (guest cookie or token) |
| POST | `/api/cart/items` | `{ sku, quantity }`: add, or add to the existing line; 409 if over 10 or over stock |
| PUT | `/api/cart/items/{sku}` | `{ quantity }`; 0 removes |
| DELETE | `/api/cart/items/{sku}` · `/api/cart` | Remove a line (idempotent) · clear |
| GET | `/api/checkout/payment-config` | Anonymous: `{ provider: fake \| stripe, publishableKey, testMode }`, which payment form to show (never the secret key) |
| GET | `/api/checkout/quote` | Signed in: the cart with subtotal, shipping and total, and whether it can be ordered |
| POST | `/api/orders` | Signed in, `Idempotency-Key` header: `{ address, payment: { paymentMethodId } or { paymentIntentId }, expectedTotal }` → 201 (200 for a repeated key); 402 declined, or `{ requiresAction, paymentIntentId, clientSecret }` for 3-D Secure; 503 payments unavailable; 409 empty cart / problems / total changed / sold out |
| GET | `/api/orders` · `/api/orders/{number}` | Signed in: your orders, newest first · one order with lines, address and timeline (404 if not yours) |
| POST | `/api/orders/{number}/cancel` | Signed in: cancel a paid order; releases stock and refunds; 409 otherwise |
| GET | `/api/admin/orders` | Admin: every customer's orders, newest first; `?status=` and `?q=` (order number or email), paged |
| GET | `/api/admin/orders/{number}` | Admin: the order plus customer, almacén, payment and refund ids, dispute and failed refund |
| POST | `/api/admin/orders/{number}/ship` | Admin, optional `{ carrier, trackingNumber }`: reservation → `Issue` movement per line; 409 if not paid, disputed, or the reservation is gone |
| POST | `/api/admin/orders/{number}/cancel` | Admin, `{ reason }`: release, refund, reason on the timeline; 409 if not paid or disputed |
| GET · POST | `/api/admin/products` | Admin: all products (`categoryId`, `status`, `q`, paged) · create (inactive; slug from the name if blank) |
| GET · PUT | `/api/admin/products/{id}` | Admin: one product with all variants, stock, `skuLocked` and `version` · edit with `version` (409 if stale) |
| POST · PUT | `/api/admin/products/{id}/variants[/{variantId}]` | Admin: add a variant · edit one (SKU locked once used; `isActive` to retire) |
| GET · POST · PUT · DELETE | `/api/admin/categories[/{id}]` | Admin: categories with product counts; delete only when empty |
| POST | `/api/stripe/webhook` | Stripe only, checked by the `Stripe-Signature` header: refunds, disputes, failed refunds, payments with no order. 400 bad signature; 404 when no webhook secret is set |
| GET | `/api/health` | Liveness (doesn't touch the database) |
| GET | `/api/health/ready` | Readiness: the database answers |

## How work is organized

The repo follows **ICM** (Interpretable Context Methodology): each feature moves through `stages/01-spec → 02-data → 03-api → 04-web → 05-ship`, each with a `CONTEXT.md` contract (inputs, process, outputs, check) and an `output/` note per feature. Specs are approved before building. `CLAUDE.md` routes the work, `_config/` holds conventions and `references/` the domain glossary and the Azure deployment.

`learn/` has lessons on the C# and .NET used in each feature.

## Layout

```
src/Storefront.Api/
  Data/         entities, DbContext, migrations, sample data
  Catalog/      queries and DTOs
  Accounts/     Identity, JWT and refresh tokens, admin seeding
  Inventory/    almacenes, stock levels, movements and transfers
  Carts/        guest and customer carts
  Orders/       checkout, orders, shipping rules
  Payments/     the payment gateway interface, Stripe and fake gateways, payment options
  Common/       shared error handling and helpers
  Controllers/  HTTP endpoints
tests/Storefront.Api.Tests/   integration tests against SQL Server
web/                          React storefront (Stylhero)
deploy/azure/                 Bicep, one-time setup script, database grant script
stages/ _config/ references/  ICM workflow
learn/                        C# and .NET lessons
```
