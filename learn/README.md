# Learning C# and .NET with Storefront

Each lesson explains the C# and .NET used by one feature, pointing at the real files, compared with TypeScript, and ends with an exercise. Read them in order.

1. [C# and .NET through the catalog code](01-csharp-dotnet-basics.md): SDK and projects, DI, records, nullability, async/await, LINQ to SQL, EF Core, controllers, xUnit.
2. [Running ASP.NET Core on AWS Lambda](02-aws-lambda.md) (history; the app now runs on Azure, see lesson 10): the hosting bridge, configuration from environment variables, what Lambda changes in how you write code.
3. [Accounts: Identity, JWT and the options pattern](03-accounts.md): inheritance and generics, authentication vs authorization, JWTs, refresh-token rotation, options pattern, transactions with retries.
4. [Almacén](04-almacen.md): enums as text, constraints, rowversion concurrency, data migrations, switch expressions, exception filters, expression trees (parts 1–3).
5. [Cart](05-cart.md): composite keys, Guid keys, filtered unique indexes, safe interpolated SQL, pattern matching, `with`, record equality, bulk deletes (parts 1–3).
6. [Checkout and orders](06-checkout.md): sequences, complex types, conditional updates for races, idempotency keys, compensating refunds, interfaces and DI lifetimes, `ConcurrentDictionary`, 201/402 (parts 1–3).
7. [Admin orders](07-admin-orders.md): nullable columns on live tables, multi-column check constraints, 401 vs 403, composing `IQueryable`, two-column `ExecuteUpdate`, concurrency between two actors, optional bodies, fakes that keep the real thing's guarantees (parts 1–3).
8. [Admin products and variants](08-admin-catalog.md): collations, database vs CLR defaults (the bool trap), rowversion as a client token, POST/PUT/204, validation in three layers, Unicode slugs, `EXISTS` and `MIN` over nothing, the `[FromQuery]` prefix trap (parts 1–3).
9. [Paying with Stripe](09-stripe.md): keeping card data off the server, closed record hierarchies and pattern matching, 3-D Secure with server-side confirm, exceptions with extra fields, `ValidateOnStart`, picking an implementation in DI, `IHttpClientFactory`, money in minor units, testing with stripe-mock and `DelegatingHandler`.
10. [Running on Azure, for free and without passwords](10-azure.md): managed identity and `DefaultAzureCredential`, Key Vault as configuration, one origin with static files and fallbacks, liveness vs readiness, migration bundles, least-privilege database users, .NET 10 file-based apps, GitHub OIDC, Bicep, forwarded headers.
11. [Fixing package security advisories](11-package-advisories.md): `dotnet list package --vulnerable`, direct vs transitive packages, `dotnet nuget why`, overriding a transitive version with a direct reference, keeping the ASP.NET Core family on one version.
12. [Stripe webhooks](12-stripe-webhooks.md): reading the raw body, HMAC signatures and constant-time comparison, `[AllowAnonymous]` with a signature, idempotent consumers through a primary key, tuple patterns, out-of-order events, racing your own transaction, filtered indexes, `array.Contains` → `IN`.
13. [Background jobs](13-background-jobs.md): `BackgroundService` and the host, `PeriodicTimer`, scopes outside a request, why one exception stops the app, set-based deletes, SQL Server application locks, raw SQL that can't be composed, idempotent steps.
