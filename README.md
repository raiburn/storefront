# Storefront

A full stack online store: an **ASP.NET Core** Web API on **SQL Server** with **Entity Framework Core**, and a React + TypeScript storefront.

## What works today

- **Catalog API**: categories, and products with search (name and description), category and price filters, in-stock filter, sorting and paging. Each product has variants (size, color), and price and stock are tracked per variant.
- **Database**: EF Core migrations, unique slugs and SKUs, and check constraints so price and stock can't go negative.
- **Tests**: xUnit integration tests run the real API against a real SQL Server started in Docker (Testcontainers), not an in-memory fake.
- **CI**: GitHub Actions builds with warnings as errors, runs the tests, and fails if the model changed without a migration.

## Roadmap

- [ ] Cart (guest and signed in)
- [ ] Checkout and orders, with stock reserved in a transaction
- [ ] Accounts with JWT auth, customer and admin roles
- [ ] Admin: products, variants, stock and orders
- [ ] React + TypeScript storefront: catalog, product page, cart, checkout, order history
- [ ] Deploy

## Run it locally

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Docker.

```sh
cp .env.example .env                      # then set MSSQL_SA_PASSWORD
docker compose up -d --wait               # SQL Server on 127.0.0.1:1433
dotnet user-secrets set "ConnectionStrings:Store" \
  "Server=127.0.0.1,1433;Database=Storefront;User Id=sa;Password=<the same password>;TrustServerCertificate=True" \
  -p src/Storefront.Api
dotnet run --project src/Storefront.Api   # applies migrations and loads a sample catalog
```

Then try `GET /api/products?search=canvas&sort=priceAsc` or `GET /api/products/flannel-shirt`. The OpenAPI document is at `/openapi/v1.json`.

## Tests

```sh
dotnet test   # starts its own SQL Server container; Docker must be running
```

## API

| Method | Path | |
| --- | --- | --- |
| GET | `/api/categories` | Categories with their number of active products |
| GET | `/api/products` | `search`, `category`, `minPrice`, `maxPrice`, `inStockOnly`, `sort` (`newest`, `priceAsc`, `priceDesc`, `name`), `page`, `pageSize` (max 100) |
| GET | `/api/products/{slug}` | One product with its variants, cheapest first; 404 if missing or inactive |
| GET | `/health` | Health check |

## Layout

```
src/Storefront.Api/
  Data/         entities, DbContext, migrations, sample data
  Catalog/      queries and DTOs
  Controllers/  HTTP endpoints
tests/Storefront.Api.Tests/   integration tests against SQL Server
```
