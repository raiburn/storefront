// Storefront on Azure, all on free tiers. Deploy into one resource group:
//   az deployment group create -g rg-storefront -f deploy/azure/main.bicep -p ...  (setup.sh does this)
// Deleting the resource group removes everything.

@description('Region. Mexico Central if it offers both the free SQL offer and F1, otherwise e.g. southcentralus.')
param location string = resourceGroup().location

@description('Short prefix for resource names.')
param name string = 'storefront'

@description('Entra group whose members administer the database (Oscar and the GitHub deploy identity).')
param sqlAdminGroupName string
param sqlAdminGroupObjectId string

@description('Object id of the person who manages secrets in Key Vault.')
param ownerPrincipalId string

@description('Object id of the GitHub deploy identity; it reads secrets to seed the first admin.')
param deployPrincipalId string

@description('Fake until Stripe test keys are in Key Vault.')
@allowed(['Fake', 'Stripe'])
param paymentsProvider string = 'Fake'

@description('Gets the budget alert email.')
param budgetEmail string

@description('First day of the current month (yyyy-MM-01), for the budget. setup.sh fills it in.')
param budgetStartDate string

// globally unique but stable names: the same resource group always gets the same suffix
var suffix = uniqueString(resourceGroup().id)
var tenantId = subscription().tenantId

// --- Web: one F1 (free) Linux plan running the API, which also serves the React build ---

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'plan-${name}'
  location: location
  sku: { name: 'F1', tier: 'Free' }
  kind: 'linux'
  properties: { reserved: true } // reserved = Linux
}

resource web 'Microsoft.Web/sites@2024-04-01' = {
  name: '${name}-${suffix}'
  location: location
  identity: { type: 'SystemAssigned' } // the managed identity: Azure gives the app its own credentials
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet Storefront.Api.dll'
      alwaysOn: false // not available on F1: the app sleeps when idle
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      appSettings: [
        { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
        // App Service's front end terminates TLS; trust its X-Forwarded-For/Proto (built into ASP.NET Core)
        { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
        { name: 'KeyVault__Uri', value: vault.properties.vaultUri }
        // no password: the app signs in to SQL with its managed identity
        { name: 'ConnectionStrings__Store', value: connectionString }
        { name: 'Payments__Provider', value: paymentsProvider }
      ]
    }
  }
}

// --- Database: Azure SQL Database free offer (serverless, pauses when idle, never bills) ---

resource sql 'Microsoft.Sql/servers@2023-08-01' = {
  name: 'sql-${name}-${suffix}'
  location: location
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true // no SQL logins or passwords at all
      principalType: 'Group'
      login: sqlAdminGroupName
      sid: sqlAdminGroupObjectId
      tenantId: tenantId
    }
  }
}

// 0.0.0.0 means "Azure services", which is how the F1 app (with no fixed outbound IP) gets in.
// Entra-only sign-in is what keeps everyone else out. CI adds and removes a rule for its runner's IP.
resource allowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: sql
  name: 'AllowAllWindowsAzureIps'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

resource db 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sql
  name: 'Storefront'
  location: location
  sku: { name: 'GP_S_Gen5_2', tier: 'GeneralPurpose', family: 'Gen5', capacity: 2 }
  properties: {
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause' // out of free allowance: pause until next month, never charge
    autoPauseDelay: 60 // minutes idle before pausing
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368 // 32 GB, the free limit
    requestedBackupStorageRedundancy: 'Local'
  }
}

var connectionString = 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${db.name};Authentication=Active Directory Default;Encrypt=True;Connect Timeout=60'

// --- Secrets: Key Vault with Azure RBAC (roles, not access policies) ---

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-${name}-${take(suffix, 8)}'
  location: location
  properties: {
    tenantId: tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

var secretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')
var secretsOfficer = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7')

resource appReadsSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, web.id, secretsUser)
  properties: { roleDefinitionId: secretsUser, principalId: web.identity.principalId, principalType: 'ServicePrincipal' }
}

resource deployReadsSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, deployPrincipalId, secretsUser)
  properties: { roleDefinitionId: secretsUser, principalId: deployPrincipalId, principalType: 'ServicePrincipal' }
}

resource ownerManagesSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, ownerPrincipalId, secretsOfficer)
  properties: { roleDefinitionId: secretsOfficer, principalId: ownerPrincipalId, principalType: 'User' }
}

// --- A $1 budget: an email if anything starts costing money ---

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'budget-${name}'
  properties: {
    category: 'Cost'
    amount: 1
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStartDate }
    notifications: {
      anySpend: {
        enabled: true
        operator: 'GreaterThan'
        threshold: 1 // percent of $1
        contactEmails: [budgetEmail]
        thresholdType: 'Actual'
      }
    }
  }
}

output webAppName string = web.name
output url string = 'https://${web.properties.defaultHostName}'
output sqlServerName string = sql.name
output keyVaultName string = vault.name
