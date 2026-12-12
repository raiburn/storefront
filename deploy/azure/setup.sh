#!/usr/bin/env bash
# One-time setup of Storefront on Azure. Run it yourself, signed in with `az login`, from the repo root:
#   bash deploy/azure/setup.sh
# It's safe to run again: every step creates the thing only if it's missing, and the Bicep deploy is idempotent.
# It asks for the Stripe test keys without echoing them; they go straight into Key Vault.
set -euo pipefail

REPO="${REPO:-raiburn/storefront}"
RG="${RG:-rg-storefront}"
LOCATION="${LOCATION:-mexicocentral}"
SQL_ADMINS="storefront-sql-admins"
DEPLOY_APP="storefront-github-deploy"

say() { printf '\n== %s\n' "$*"; }

say "Signed in as"
az account show --query "{subscription:name, user:user.name}" -o table
ME=$(az ad signed-in-user show --query id -o tsv)
EMAIL=$(az ad signed-in-user show --query "mail || userPrincipalName" -o tsv)
TENANT=$(az account show --query tenantId -o tsv)
SUBSCRIPTION=$(az account show --query id -o tsv)

say "Resource group $RG in $LOCATION"
az group create -n "$RG" -l "$LOCATION" -o none

say "GitHub deploy identity (OIDC: GitHub proves who it is, no stored password)"
APP_ID=$(az ad app list --display-name "$DEPLOY_APP" --query "[0].appId" -o tsv)
if [ -z "$APP_ID" ]; then APP_ID=$(az ad app create --display-name "$DEPLOY_APP" --query appId -o tsv); fi
SP_ID=$(az ad sp list --filter "appId eq '$APP_ID'" --query "[0].id" -o tsv)
if [ -z "$SP_ID" ]; then SP_ID=$(az ad sp create --id "$APP_ID" --query id -o tsv); fi
# only the repo's "production" environment may sign in as this identity
if [ -z "$(az ad app federated-credential list --id "$APP_ID" --query "[?name=='github-production'].name" -o tsv)" ]; then
  az ad app federated-credential create --id "$APP_ID" -o none --parameters "{
    \"name\": \"github-production\",
    \"issuer\": \"https://token.actions.githubusercontent.com\",
    \"subject\": \"repo:$REPO:environment:production\",
    \"audiences\": [\"api://AzureADTokenExchange\"]
  }"
fi
# Contributor on this resource group only: deploy the app, open and close its own SQL firewall rule
az role assignment create --assignee-object-id "$SP_ID" --assignee-principal-type ServicePrincipal \
  --role Contributor --scope "/subscriptions/$SUBSCRIPTION/resourceGroups/$RG" -o none

say "Database admins group: you and the deploy identity (it runs the migrations)"
GROUP_ID=$(az ad group list --display-name "$SQL_ADMINS" --query "[0].id" -o tsv)
if [ -z "$GROUP_ID" ]; then GROUP_ID=$(az ad group create --display-name "$SQL_ADMINS" --mail-nickname "$SQL_ADMINS" --query id -o tsv); fi
for MEMBER in "$ME" "$SP_ID"; do
  if [ "$(az ad group member check --group "$GROUP_ID" --member-id "$MEMBER" --query value -o tsv)" != "true" ]; then
    az ad group member add --group "$GROUP_ID" --member-id "$MEMBER"
  fi
done

say "Stripe test keys (leave empty to keep the fake payment gateway). Typing is hidden."
read -r -s -p "Stripe secret key (sk_test_...): " STRIPE_SECRET; echo
read -r -s -p "Stripe publishable key (pk_test_...): " STRIPE_PUBLISHABLE; echo
if [[ -n "$STRIPE_SECRET" && "$STRIPE_SECRET" != sk_test_* ]]; then echo "Only sk_test_ keys here." >&2; exit 1; fi
PROVIDER=Fake; [ -n "$STRIPE_SECRET" ] && PROVIDER=Stripe

say "Infrastructure (Bicep): App Service F1, Azure SQL free offer, Key Vault, a \$1 budget"
az deployment group create -g "$RG" -n storefront -f deploy/azure/main.bicep -o none -p   location="$LOCATION" sqlAdminGroupName="$SQL_ADMINS" sqlAdminGroupObjectId="$GROUP_ID"   ownerPrincipalId="$ME" deployPrincipalId="$SP_ID" paymentsProvider="$PROVIDER"   budgetEmail="$EMAIL" budgetStartDate="$(date +%Y-%m-01)"
output() { az deployment group show -g "$RG" -n storefront --query "properties.outputs.$1.value" -o tsv; }
WEBAPP=$(output webAppName); SQL=$(output sqlServerName); VAULT=$(output keyVaultName); URL=$(output url)

say "Secrets into Key Vault ($VAULT). Role assignments can take a minute to apply; retrying until they do."
put() { # name value: never echoed
  for _ in $(seq 1 12); do
    az keyvault secret set --vault-name "$VAULT" -n "$1" --value "$2" -o none 2>/dev/null && return 0
    sleep 10
  done
  echo "Couldn't write $1 to Key Vault" >&2; return 1
}
if ! az keyvault secret show --vault-name "$VAULT" -n Jwt--SigningKey -o none 2>/dev/null; then
  put Jwt--SigningKey "$(openssl rand -base64 48)" # made once; changing it signs everyone out
fi
if [ -n "$STRIPE_SECRET" ]; then
  put Payments--Stripe--SecretKey "$STRIPE_SECRET"
  put Payments--Stripe--PublishableKey "$STRIPE_PUBLISHABLE"
fi
if ! az keyvault secret show --vault-name "$VAULT" -n Admin--Password -o none 2>/dev/null; then
  read -r -p "First admin's email: " ADMIN_EMAIL
  read -r -s -p "First admin's password (8+ characters, hidden): " ADMIN_PASSWORD; echo
  put Admin--Email "$ADMIN_EMAIL"
  put Admin--Password "$ADMIN_PASSWORD"
fi

say "GitHub: the production environment (OIDC trusts only it) and the ids the deploy needs (ids, not secrets)"
gh api -X PUT "repos/$REPO/environments/production" --silent \
  -F "deployment_branch_policy[protected_branches]=false" -F "deployment_branch_policy[custom_branch_policies]=true"
gh api -X POST "repos/$REPO/environments/production/deployment-branch-policies" -f name=main --silent 2>/dev/null || true
for kv in "AZURE_CLIENT_ID=$APP_ID" "AZURE_TENANT_ID=$TENANT" "AZURE_SUBSCRIPTION_ID=$SUBSCRIPTION" \
          "AZURE_RESOURCE_GROUP=$RG" "AZURE_WEBAPP=$WEBAPP" "AZURE_SQL_SERVER=$SQL" "AZURE_KEYVAULT=$VAULT"; do
  gh variable set "${kv%%=*}" --repo "$REPO" --body "${kv#*=}"
done

say "Done. The next merge to main deploys to $URL"
echo "To deploy now: gh workflow run Deploy --repo $REPO"
