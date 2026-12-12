# AWS plan (the earlier plan, replaced by Azure)

> **Superseded on 2026-12-09.** The app deploys to Azure instead; see `references/azure.md`. The Lambda hosting code and `deploy/aws/` were removed then. They're in git history before that date. This page stays because the reasons are still a good interview answer: the app was written cloud-portable (configuration from the environment, no local disk, migrations outside the app), and moving cost a hosting line and a template.

The SAM template is `deploy/aws/template.yaml`.

```
Browser ──► CloudFront + S3 (React build)
        └─► API Gateway HTTP API ──► Lambda (ASP.NET Core, dotnet10, arm64) ──► RDS SQL Server
                                                   ▲
                                         Secrets Manager (connection string)
```

## How the code is ready for it

- `Program.cs` calls `AddAWSLambdaHosting(LambdaEventSource.HttpApi)`. Locally it does nothing; on Lambda it turns API Gateway events into normal ASP.NET Core requests. Same controllers, same tests.
- The connection string comes from configuration, so on Lambda it's the environment variable `ConnectionStrings__Store`, filled from Secrets Manager by `template.yaml`. No secret is in the repo.
- SQL errors that are usually temporary (dropped connections, failovers) are retried (`EnableRetryOnFailure`).
- Migrations never run on Lambda start. They run once per deploy from CI: `dotnet ef database update`.
- Nothing may depend on local disk, background work after the response, or memory kept between requests: a Lambda instance can be frozen or replaced at any time.
- **One origin.** CloudFront serves the React build and forwards `/api/*` to API Gateway, so the browser sees one site. The refresh-token cookie (`SameSite=Strict`, `Path=/api/auth`) needs that, and there's no CORS preflight. `Cors:Origins` is only a fallback for a separately hosted frontend.

## Steps when we go live

1. RDS for SQL Server (Express edition is the cheapest), in a private subnet. The Lambda needs VPC access to reach it, which the template will gain then (`VpcConfig`).
2. A Secrets Manager secret `{"Store": "Server=...;Database=Storefront;User Id=...;Password=...;Encrypt=True", "JwtSigningKey": "<48+ random characters>", "StripeSecretKey": "sk_...", "StripePublishableKey": "pk_..."}`. Stripe also needs `Payments__Provider=Stripe` (and, once there is a public URL, a webhook signing secret).
   After migrations, CI runs `dotnet Storefront.Api.dll seed-admin` once with `Admin__Email`/`Admin__Password` to create the first admin.
3. `sam build && sam deploy --guided` from this folder, with the secret's ARN and the web origin.
4. CI deploys with GitHub OIDC (a role to assume, no stored AWS keys), the same idea as Stylhero's npm publishing.

## Cost note

Lambda and API Gateway cost almost nothing at portfolio traffic. RDS SQL Server is the expensive part; check the free tier on your account before creating it.
