# Spec: Deploy to Azure

Status: **approved 2026-12-09**.

## Goal
Storefront runs on a public HTTPS URL on **Azure** for **$0 a month**, so Oscar can show the live app in the January 2027 interview. The company uses Azure. A merge to `main` deploys automatically after CI passes. There are no stored cloud passwords anywhere: GitHub signs in to Azure with OIDC, and the app signs in to the database and Key Vault with its **managed identity**.

This replaces the AWS plan (`references/aws.md`, `deploy/aws/`). The company is on Azure, and Azure is the only cloud that hosts SQL Server for free.

## Shape
```
Browser ──► App Service (Linux, Free F1) ── ASP.NET Core API + the React build (wwwroot), one origin
                     │ managed identity
                     ├──► Azure SQL Database (free offer: serverless, auto-pause)
                     └──► Key Vault (JWT signing key, Stripe keys)
GitHub Actions ──OIDC──► deploy (Bicep for the infrastructure, zip deploy for the app, EF migration bundle)
```

**Why the API serves the React build:** the refresh-token cookie is `SameSite=Strict; Path=/api/auth`, which needs the page and the API on one site. On AWS, CloudFront did that. Static Web Apps can only forward `/api` to another backend on its paid plan. Serving `wwwroot` from the API is free, makes one deploy, and needs no CORS.

## Cost ($0, and what could change that)
| Piece | Tier | Free limit |
| --- | --- | --- |
| App Service plan | F1 (Free), Linux | 60 CPU minutes a day, 1 GB RAM. It sleeps when idle; the first request after that takes a few seconds. |
| Azure SQL Database | Free offer, serverless | 100,000 vCore seconds, 32 GB data and 32 GB backup a month, for the lifetime of the subscription. **Set to auto-pause when the allowance runs out**, so it never bills. |
| Key Vault | Standard | Billed per 10,000 operations. The app reads its secrets once at startup, so this is effectively $0. |
| GitHub Actions | public repo | free |

A budget alert at $1 on the subscription catches mistakes.

## Rules (each becomes a test or a check)
1. The app starts on Azure with **no secrets in app settings**. The connection string carries no password (`Authentication=Active Directory Default`). The JWT signing key and Stripe keys come from Key Vault through the managed identity.
2. Locally nothing changes: Docker SQL Server, user-secrets, `dotnet run`. Key Vault is only used when `KeyVault:Uri` is set.
3. One origin: `GET /` and any non-`/api` path serve the React app (client-side routes fall back to `index.html`), and `/api/*` is the API. Static files are cached; `index.html` isn't.
4. Behind App Service's proxy the app sees the real scheme and client IP (forwarded headers). That keeps `Secure` cookies, HTTPS redirects and the auth rate limit correct.
5. `GET /api/health` returns 200 when the app is up and reports whether the database answered. App Service's health check uses it.
6. A paused database is not an error to the shopper: the first query after a pause is retried until the database wakes (connection timeout plus EF's retry on failure), with a test against a closed port.
7. Migrations run **once per deploy, from CI**, never on app start, and before the new code goes live. CI runs an EF **migration bundle**; it is idempotent, so re-running a deploy is safe.
8. The first admin is created once, by CI, with `seed-admin` (as today); running it again does nothing.
9. CI deploys only from `main` and only after the `api` and `web` jobs pass. GitHub signs in to Azure with OIDC, and no Azure secret is stored in GitHub (only the client, tenant and subscription ids, which aren't secret).
10. All infrastructure is in **Bicep** in `deploy/azure/`, so `az deployment group create` from scratch rebuilds everything.
11. Stripe runs in test mode on Azure with Oscar's test keys (after he rolls the one pasted in chat). Live keys are out of scope.

## Data
No schema change. The same migrations run against Azure SQL Database, which is the same engine (Azure SQL supports everything we use: sequences, `rowversion`, filtered indexes).

## API
| Method | Path | |
| --- | --- | --- |
| GET | `/api/health` | `{ status, database }`, anonymous. 200 if the app is up. |
| GET | `/*` (non-API) | The React app (`index.html` fallback). |

## Screens
None new. The web build goes into the API's `wwwroot` at publish time.

## Out of scope
- A custom domain. The URL is `https://<name>.azurewebsites.net`; F1 can't bind a custom domain with TLS.
- Staging slots (not on F1).
- Stripe webhooks: their own feature next, now that there will be a public URL.
- Live Stripe keys, email sending, and scaling beyond one instance.

## Decisions (Oscar, 2026-12-09: all four recommended answers)
1. App Service F1 (Free), Linux.
2. Migrations from CI: temporary firewall rule, migration bundle, rule removed.
3. Remove the AWS Lambda code and `deploy/aws/`; keep `references/aws.md` and lesson 02 as the earlier plan.
4. Bicep in `deploy/azure/`.

## Open questions as asked (recommended answer first)
1. **Where the API runs.**
   **Recommended: App Service F1 (Free).** The ASP.NET Core app runs as is, it's the classic .NET-on-Azure host, and it's $0. Its catch is 60 CPU minutes a day and a sleep when idle.
   Alternative: Container Apps with its free monthly grant. It scales to zero and teaches Docker, but needs a Dockerfile and an image registry.
2. **How migrations reach the database from CI.**
   **Recommended:** CI opens a firewall rule for the runner's IP, runs the migration bundle, and removes the rule (in an `always()` step).
   Alternative: migrate at app startup. That's simpler, but a bad migration then takes the site down instead of failing the deploy.
3. **The AWS code.**
   **Recommended:** remove `AddAWSLambdaHosting`, its package and `deploy/aws/`, and keep `references/aws.md` and lesson 02 marked as "the earlier plan" (it's still a good interview story: "the app was cloud-portable; we moved because…").
   Alternative: keep both deploy targets.
4. **Infrastructure as code.**
   **Recommended: Bicep**, Azure's own language and what Azure shops use.
   Alternatives: Terraform, or create it in the portal and only automate the app deploy.

Defaults I'll use unless you say otherwise:
- Region **Mexico Central**, if it offers the free SQL offer and F1; otherwise South Central US.
- Names `storefront-<short random>`.
- One resource group, `rg-storefront`, so deleting it removes everything.

## What Oscar does (things I can't do for him)
- Create the Azure account or subscription, and sign in with `az login` in his own terminal.
- Create the GitHub OIDC trust. I'll give the exact `az` commands; they need his sign-in.
- Put the Stripe test keys and the first admin's password into Key Vault or GitHub himself.

## What it teaches (lesson 10)
- **Managed identity and `DefaultAzureCredential`**: passwordless access to SQL and Key Vault. The same code works locally with `az login`.
- The **Key Vault configuration provider**: secrets become ordinary `IConfiguration` keys, so `IOptions<T>` doesn't change.
- **Forwarded headers**, and why an app behind a proxy needs them.
- **Static files plus `MapFallbackToFile`**: one ASP.NET Core app serving an SPA.
- **Health checks** (`AddHealthChecks().AddDbContextCheck`).
- **EF migration bundles**, and connection resiliency for a database that sleeps.
- **Bicep** basics and **GitHub OIDC**. Each is compared with what Oscar knows from Vercel and from npm trusted publishing.
