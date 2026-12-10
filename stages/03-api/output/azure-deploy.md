# API: Deploy to Azure

## As built
- **Key Vault configuration** (`Program.cs`): when `KeyVault:Uri` is set, secrets are added as a configuration provider with `DefaultAzureCredential` (managed identity on App Service, Azure CLI in CI). `--` in a secret name becomes `:`.
- **One origin:** `UseStaticFiles` serves `wwwroot` (the React build, copied in at deploy). Assets are cached for a year (`immutable`) and `index.html` is `no-cache`. `MapFallback("/api/{**path}")` returns 404; `MapFallbackToFile("index.html")` serves every other path without a file extension.
- **Health:** `GET /api/health` is liveness and doesn't touch the database. `GET /api/health/ready` runs `AddDbContextCheck<StoreDbContext>`.
- **Removed:** `AddAWSLambdaHosting`, the `Amazon.Lambda.AspNetCoreServer.Hosting` package, `deploy/aws/`, and the old `/health` at the root.
- **Added packages:** Azure.Identity 1.21.0, Azure.Extensions.AspNetCore.Configuration.Secrets 1.5.2, Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore 10.0.15.

## Changes from the spec, and why
- **App Service's health check isn't turned on.** It pings every minute. If it used readiness, the free database would never pause and would burn its monthly allowance in days; with liveness it would mostly keep the F1 app awake, which spends its 60 CPU minutes a day. On one instance it can't replace anything anyway. Readiness is for CI's smoke test.
- **Forwarded headers** come from App Service's built-in `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (in Bicep) rather than our own code. It's documented ASP.NET Core behavior for exactly this proxy; the app has no rate limiter yet that would need tests around client IPs.
- **Rule 6 (paused database)** relies on `EnableRetryOnFailure`, which already retries 40613, plus `Connect Timeout=60` in the connection string. There's no automated test, because a paused Azure database can't be reproduced in Testcontainers.

## Found while building
- In `dotnet ef`, **`-c` is `--context`, not configuration**: `migrations bundle -c Release` failed with "No DbContext named 'Release'". The workflow uses `--configuration Release`.
- `Microsoft.Data.SqlClient` 7+ moved Entra sign-in into a separate package, so `grant-app.cs` uses 6.1.7 (the version EF uses) and pins `System.Security.Cryptography.Pkcs` 10.0.13, because 6.1.7 brings in 9.0.11, which has two advisories.
- `dotnet list package --vulnerable` flags two advisories that were already on `main`: `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.15 (moderate) and `Microsoft.Bcl.Cryptography` 10.0.2 (high, through JwtBearer → IdentityModel). They're not part of this feature; see the ship note.

## Tests (221, up from 213)
`HostingTests`: liveness, readiness, page routes serve `index.html` uncached (3 routes), assets cached for a year, unknown `/api` paths are 404 and not HTML (2 paths), and a missing asset is a 404. The old root `/health` test was removed.

Also checked by hand: a Release publish with the real web build in `wwwroot`, run in Production mode on port 5090 against the dev database. All routes answered as above, and the app worked in the browser from one origin.
