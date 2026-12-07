# Conventions

## General
- Code, identifiers and API in English. Domain words from Mexican retail keep their Spanish name in `references/domain.md` with the English one used in code (almacén → `Warehouse`).
- Small PRs, one feature each, through the stages in `stages/`.

## C# / API
- .NET 10 (LTS), nullable reference types on, warnings are errors in CI.
- One folder per feature in `src/Storefront.Api/` (`Catalog/`, `Inventory/`…) holding its DTOs and service. Entities and `StoreDbContext` stay in `Data/`.
- DTOs are `record`s; entities are classes. Never return an entity from a controller.
- Business rules live in services. Controllers only validate input, call the service and pick the status code.
- Every async method takes a `CancellationToken ct` and passes it on.
- Read queries project with `Select` into DTOs (no `Include` + mapping in memory).
- Money is `decimal` with `HasPrecision(10, 2)`. Quantities are `int`.
- Errors: `ValidationProblem` (400) for bad input, `NotFound` (404), `Conflict` (409) for rule violations like not enough stock.

## Data
- Every table gets the indexes its queries need, unique keys for natural keys (slug, SKU, code) and check constraints for invariants (stock ≥ 0).
- Migrations are reviewed by hand before committing. Data moves go in the migration, not in app code.
- Rows that many requests update at once (stock) use a `rowversion` concurrency token.

## Tests
- xUnit integration tests through HTTP (`WebApplicationFactory`) against SQL Server in Docker (Testcontainers).
- A test class that changes data creates its own data and doesn't depend on other tests' order.

## Web
- React + TypeScript + Vite, components from `@stylhero/ui`, icons from `lucide-react`.
- Types in `api.ts` mirror the C# DTOs (camelCase).
- Tests with Vitest + Testing Library, querying by role and label.
