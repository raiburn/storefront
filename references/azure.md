# Azure deployment

Storefront runs on Azure free tiers. Everything is in `deploy/azure/main.bicep`, in one resource group, `rg-storefront`.

```
Browser ──► App Service (Linux F1) ── ASP.NET Core API + React build in wwwroot (one origin)
                 │ managed identity
                 ├──► Azure SQL Database "Storefront" (free offer, serverless, auto-pause)
                 └──► Key Vault (Jwt--SigningKey, Payments--Stripe--*, Admin--*)
GitHub Actions ──OIDC──► Deploy workflow: migration bundle → grant-app.cs → seed-admin → zip deploy → smoke test
```

## Free limits and what happens at them
- **App Service F1:** 60 CPU minutes a day and 1 GB RAM. The app sleeps when idle (no Always On), so the first request after that takes a few seconds. No custom domain with TLS, and no deployment slots. The background job (`Jobs/`) sleeps with the app, so carts are cleaned and orphan charges refunded on the next visit.
- **SQL free offer:** each month, 100,000 vCore seconds, 32 GB of data and 32 GB of backups. It pauses after 60 idle minutes and wakes on the next connection (up to about a minute; EF retries error 40613). When the month's allowance runs out it **pauses until next month** (`freeLimitExhaustionBehavior: AutoPause`), so it never bills. Each wake costs at least an hour at 0.5 vCore, which is 1,800 vCore seconds, so roughly 55 wake-ups a month. Don't point an uptime monitor at `/api/health/ready`; use `/api/health`.
- **Key Vault:** billed per 10,000 operations. The app reads secrets once at startup, so it's effectively $0.
- **Budget:** $1 a month, with an email on any spend.

## Who can do what
| Identity | Rights |
| --- | --- |
| Web app (system-assigned managed identity) | Key Vault Secrets User; database user with `db_datareader` and `db_datawriter` |
| GitHub deploy (`storefront-github-deploy`, OIDC subject `repo:raiburn/storefront:environment:production`) | Contributor on `rg-storefront`; Key Vault Secrets User; member of `storefront-sql-admins` |
| `storefront-sql-admins` (Oscar + GitHub deploy) | Entra admin of the SQL server (Entra-only authentication, no SQL logins) |
| Oscar | Key Vault Secrets Officer |

Firewall: "Allow Azure services" (0.0.0.0) lets the app in, since F1 has no fixed outbound IP. Entra-only sign-in keeps everyone else out. CI opens and closes a rule for its runner.

## Common tasks
- **First setup or repair:** run `bash deploy/azure/setup.sh` after `az login`. It's safe to re-run.
- **Deploy:** merge to `main` (it deploys after CI), or run `gh workflow run Deploy`.
- **Change a Stripe key:** `az keyvault secret set --vault-name <vault> -n Payments--Stripe--SecretKey --value <key>`, then restart the app (`az webapp restart -g rg-storefront -n <app>`), since secrets are read at startup.
- **Query the database:** use the portal's Query editor while signed in as a member of `storefront-sql-admins`, or `sqlcmd` with `--authentication-method ActiveDirectoryDefault` after adding your IP to the firewall.
- **Remove everything:** `az group delete -n rg-storefront`. The vault stays soft-deleted for 7 days, and its name stays reserved until it's purged.
