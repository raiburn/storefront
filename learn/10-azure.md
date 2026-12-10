# Lesson 10 · Running on Azure, for free and without passwords

Storefront moves from "ready for AWS" to "deployed on Azure". The company you're interviewing with uses Azure, and Azure is the only cloud that hosts SQL Server for free. The interesting part isn't the clicking. It's that **nothing stores a password**: GitHub, the app and the database all prove who they are with identities that Azure issues.

Files: `src/Storefront.Api/Program.cs`, `deploy/azure/main.bicep`, `deploy/azure/setup.sh`, `deploy/azure/grant-app.cs`, `.github/workflows/deploy.yml`, `tests/Storefront.Api.Tests/HostingTests.cs`.

## 1. Managed identity: the app's own login

`main.bicep:48`

```bicep
identity: { type: 'SystemAssigned' }
```

That line asks Azure to create an identity in Entra ID (Azure's user directory) that belongs to the web app and lives and dies with it. Code running in the app can ask a local endpoint for a token for that identity; there's no secret for anyone to copy.

Then **roles** say what it may do: "Key Vault Secrets User" on the vault (`main.bicep`, `appReadsSecrets`), and a database user with read and write rights (section 6).

In TypeScript terms: on Vercel you paste `DATABASE_URL=postgres://user:password@…` into the dashboard, and anyone who can read the settings has the password. Here the setting is `Authentication=Active Directory Default` (`main.bicep:114`): it says *how* to sign in, not *with what*.

## 2. `DefaultAzureCredential`: one line, every environment

`Program.cs:26`

```csharp
if (builder.Configuration["KeyVault:Uri"] is { Length: > 0 } vaultUri)
    builder.Configuration.AddAzureKeyVault(new Uri(vaultUri), new DefaultAzureCredential());
```

`DefaultAzureCredential` tries a list of sign-in methods in order and uses the first that works:
- environment variables;
- workload identity;
- **managed identity**, which is what answers on App Service;
- Visual Studio;
- **Azure CLI**, which is what answers in CI after `azure/login`, and on your laptop after `az login`.

So the same line works everywhere. SqlClient's `Authentication=Active Directory Default` uses the same chain, which is why the CI migration step needs no password either.

`is { Length: > 0 } vaultUri` is a **property pattern** with a declaration. It means "is not null, has Length > 0, and call it `vaultUri`", like `const vaultUri = config.x; if (vaultUri) …` in one expression.

## 3. Key Vault as configuration

Secret names can't contain `:`, so Key Vault uses `--`, and the provider turns `Payments--Stripe--SecretKey` into the configuration key `Payments:Stripe:SecretKey`. Nothing else changes: `IOptions<PaymentsOptions>` and its `ValidateOnStart` from lesson 9 read it exactly as they read user-secrets locally. **Configuration providers are layered**:

> appsettings.json → appsettings.{Environment}.json → user-secrets (Development) → environment variables → Key Vault

A later provider wins. Locally `KeyVault:Uri` isn't set, so the last layer isn't there.

## 4. One origin: the API serves the React app

`Program.cs:146–161`

```csharp
app.UseStaticFiles(staticFiles);                              // wwwroot/assets/index-3f9a.js …
app.MapFallback("/api/{**path}", () => Results.NotFound());   // unknown API path: 404
app.MapFallbackToFile("index.html", staticFiles);             // any other page: the React app
```

Why: the refresh-token cookie is `SameSite=Strict`, so the browser sends it only when the page and the API are the same site. A fallback is a route with the lowest priority: it runs only when nothing else matched. `MapFallbackToFile` uses the pattern `{*path:nonfile}`, so `/orders/SF-100001` gets `index.html` (React Router takes over), but `/assets/missing.js` (it has a file extension) stays a 404. Without the `/api/{**path}` fallback, a typo'd API call would get HTML back, and the page would fail parsing JSON with a confusing error. Routing prefers the more specific template, `api/…`, over the catch-all.

**Caching:** Vite names assets after a hash of their content, so a year of `immutable` caching is safe, because a changed file gets a new name. `index.html` lists the current asset names, so it is `no-cache`: the browser checks for a newer copy every time. `HostingTests` checks both.

## 5. Health: liveness vs readiness

`Program.cs:156–157`
- `/api/health` (liveness) only answers "the process is up".
- `/api/health/ready` (readiness) also opens a database connection (`AddDbContextCheck`).

Why two: the free database pauses after an hour idle, and each wake-up spends its monthly allowance. Something pinging readiness every minute would keep it awake until the allowance ran out. CI's smoke test uses readiness once per deploy.

A paused database answers error 40613 ("database not available") while it wakes, which takes up to about a minute. `EnableRetryOnFailure` (`Program.cs:35`) already treats 40613 as transient and retries, and `Connect Timeout=60` gives each attempt time. The shopper sees a slow first page, not an error.

## 6. Migrations from CI, then a least-privilege user

`.github/workflows/deploy.yml:49–75`:
1. **Migration bundle** (`dotnet ef migrations bundle`): one executable holding every migration, that applies the missing ones. CI doesn't need the EF tools or the source at run time, and it's idempotent.
2. It runs **before** the new code goes live: a bad migration fails the deploy and the old site keeps working.
3. The database's firewall only lets in Azure services, so CI adds a rule for its runner's IP and deletes it in an `if: always()` step, which runs even if a step failed (like `finally`).
4. `grant-app.cs` gives the web app's identity `db_datareader` and `db_datawriter`, and **not** `db_ddladmin`. If someone got the app to run their SQL, they still couldn't drop a table.

`grant-app.cs` is a **.NET 10 file-based app**: one `.cs` file with `#:package` lines at the top, run with `dotnet run grant-app.cs`. There's no `.csproj` to keep. It's like running a `.ts` file with `npx tsx`.

The interesting line is the SQL. `CREATE USER` can't take a parameter, so the name is passed as `@name` and quoted **on the server** with `QUOTENAME` before the dynamic `EXEC`. Concatenating the name in C# would be SQL injection.

## 7. GitHub OIDC

`deploy.yml:11` `id-token: write` lets the job ask GitHub for a signed token that says "I'm repo raiburn/storefront, environment production". `setup.sh` told Azure to trust exactly that subject (the federated credential), so `azure/login` swaps the token for an Azure one. It's the same idea as npm trusted publishing in Stylhero: the trust is between the two services, and there's no key to leak or rotate. The ids in GitHub variables (client, tenant, subscription) aren't secrets.

## 8. Bicep

`main.bicep` declares *what should exist*, and Azure works out what to create or change, like a React component describing the UI instead of DOM calls. Running it twice changes nothing. Things to notice:
- `uniqueString(resourceGroup().id)` gives globally unique names that are stable for this resource group.
- `json('0.5')`: Bicep has no decimals, so the free database's minimum of half a vCore is written this way.
- Role assignments use `guid(...)` names, so re-deploying finds the same assignment instead of creating a duplicate.
- `freeLimitExhaustionBehavior: 'AutoPause'` is the line that keeps the bill at $0: when the month's free allowance runs out, the database waits for next month instead of charging.

## 9. Forwarded headers

App Service ends HTTPS at its front end and sends your app plain HTTP with `X-Forwarded-Proto: https` and `X-Forwarded-For: <client IP>`. ASP.NET Core ignores those headers by default (anyone could send them). `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (`main.bicep:62`) trusts them. That's right here because nothing can reach the app except through that front end. Without it, `Request.IsHttps` is false and `Connection.RemoteIpAddress` is the proxy's.

## Exercise

**Make readiness say *what* is wrong.** Today `/api/health/ready` answers the word `Healthy` or `Unhealthy`.

1. Give `MapHealthChecks` a `HealthCheckOptions` with a `ResponseWriter` that writes JSON: `{ "status": "Healthy", "checks": { "StoreDbContext": { "status": "Healthy", "ms": 12 } } }`.
2. Name the check (`AddDbContextCheck<StoreDbContext>("database")`) and add a tag `ready`. Then make liveness use `MapHealthChecks("/api/health", new() { Predicate = _ => false })`, which runs no checks, instead of the hand-written `MapGet`.
3. Update `HostingTests` and the smoke test in `deploy.yml`.

Why is it wrong to put the exception message in the public JSON?
