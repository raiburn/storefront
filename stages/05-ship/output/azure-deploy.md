# Ship: Deploy to Azure

- Branch `feature/azure-deploy`, stacked on `feature/stripe` (PR #8). Its PR targets `feature/stripe` until #8 merges; GitHub then retargets it to `main`.
- Lesson: `learn/10-azure.md`, linked from `learn/README.md`. Lesson 02 (Lambda) and `references/aws.md` are marked as the earlier plan.
- README: Azure feature text, health endpoints, CI and roadmap. `references/azure.md`: limits, who can do what, and common tasks. CLAUDE.md: the secrets rule now names Key Vault.
- CI gained an `infra` job: it compiles the Bicep and builds `grant-app.cs` with warnings as errors.

## Going live (Oscar; I can't sign in to Azure for you)
1. Create an Azure account and subscription (the free account works), install the Azure CLI (`winget install Microsoft.AzureCLI`), and run `az login` in your own terminal.
2. First, roll the Stripe test secret key that was pasted in chat.
3. From the repo root: `bash deploy/azure/setup.sh`. It asks (with hidden typing) for the Stripe test keys and the first admin's email and password, and writes them straight into Key Vault. It creates the resource group, the GitHub OIDC identity, the database admins group, all resources from Bicep, and the GitHub `production` environment with its variables.
4. Merge, or run `gh workflow run Deploy`. The workflow migrates, grants, seeds the admin, deploys, and smoke-tests `/api/health/ready` and `/`.
5. Check by hand: open the URL, place an order with `4242…`, see it in the admin, cancel it, and see the refund in Stripe.

If Mexico Central doesn't offer the free SQL offer or F1, run `LOCATION=southcentralus bash deploy/azure/setup.sh`.

## Open
- **Not yet run against real Azure.** `setup.sh`, the Bicep and the Deploy workflow haven't run, because that needs Oscar's subscription. Expect small fixes on the first run (API versions, region availability, how long role assignments take to apply).
- Known advisories already on `main`: `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.15 (moderate) and `Microsoft.Bcl.Cryptography` 10.0.2 (high, through JwtBearer). Fix them in a separate PR: check for a 10.0.x patch, or pin `Microsoft.Bcl.Cryptography` to a fixed version.
- Stripe webhooks: next, now that there will be a public URL.
- Exercise in lesson 10: JSON health output.
