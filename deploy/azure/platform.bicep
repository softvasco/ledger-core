// Everything the apps need before they can start. Deploy this first, then apps.bicep.
import { roles } from 'roles.bicep'

param location string = resourceGroup().location

@description('Goes in front of every resource name.')
@minLength(3)
@maxLength(12)
param name string = 'ledger'

@description('Entra user or group that administers the database.')
param sqlAdminLogin string

@description('Object id of that user or group.')
param sqlAdminObjectId string

// registry, vault, storage, SQL and Service Bus names are unique across Azure
var unique = '${name}${uniqueString(resourceGroup().id)}'

// one identity per app, and roles below give each only what it uses
var apps = ['api', 'admin', 'functions']
var api = 0
var admin = 1
var functions = 2

// user-assigned: a system one only exists once the app does, too late to pull its first image
resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = [
  for app in apps: {
    name: '${name}-${app}'
    location: location
  }
]

resource logs 'Microsoft.OperationalInsights/workspaces@2025-07-01' = {
  name: '${name}-logs'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${name}-insights'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
  }
}

// preview for the OpenTelemetry agent, which the stable versions leave out
resource environment 'Microsoft.App/managedEnvironments@2025-10-02-preview' = {
  name: '${name}-env'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    // the agent sets OTEL_EXPORTER_OTLP_ENDPOINT in every app, which is what turns their exporter on
    appInsightsConfiguration: { connectionString: insights.properties.ConnectionString }
    openTelemetryConfiguration: {
      tracesConfiguration: { destinations: ['appInsights'] }
      logsConfiguration: { destinations: ['appInsights'] }
    }
  }
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' = {
  name: unique
  location: location
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource pullImages 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for (app, i) in apps: {
    name: guid(registry.id, app, roles.acrPull)
    scope: registry
    properties: {
      principalId: identities[i].properties.principalId
      principalType: 'ServicePrincipal'
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.acrPull)
    }
  }
]

resource vault 'Microsoft.KeyVault/vaults@2026-02-01' = {
  name: take('${name}-${uniqueString(resourceGroup().id)}', 24)
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enablePurgeProtection: true
  }
}

resource adminReadsSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identities[admin].id, roles.vaultReader)
  scope: vault
  properties: {
    principalId: identities[admin].properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.vaultReader)
  }
}

// officer and not user: the Functions host writes its own access keys here
resource functionsManageSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identities[functions].id, roles.vaultOfficer)
  scope: vault
  properties: {
    principalId: identities[functions].properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.vaultOfficer)
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2025-08-01' = {
  name: take(unique, 24)
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    minimumTlsVersion: 'TLS1_2'
  }
}

resource functionsOwnBlobs 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, identities[functions].id, roles.blobOwner)
  scope: storage
  properties: {
    principalId: identities[functions].properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobOwner)
  }
}

resource sql 'Microsoft.Sql/servers@2025-01-01' = {
  name: unique
  location: location
  properties: {
    minimalTlsVersion: '1.2'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      login: sqlAdminLogin
      sid: sqlAdminObjectId
      tenantId: tenant().tenantId
    }
  }

  // this range means "from inside Azure", any tenant; the Entra-only sign-in is what keeps the others out
  resource fromAzure 'firewallRules' = {
    name: 'AllowAllWindowsAzureIps'
    properties: {
      startIpAddress: '0.0.0.0'
      endIpAddress: '0.0.0.0'
    }
  }

  // not serverless: the outbox relay polls all day, so the database would never pause
  resource database 'databases' = {
    name: 'ledger'
    location: location
    sku: { name: 'S0', tier: 'Standard' }
  }
}

module bus 'servicebus.bicep' = {
  name: 'servicebus'
  params: {
    location: location
    name: unique
    apiPrincipalId: identities[api].properties.principalId
    functionsPrincipalId: identities[functions].properties.principalId
  }
}

output registry string = registry.name
output vault string = vault.name
output sqlServer string = sql.properties.fullyQualifiedDomainName
output serviceBus string = bus.outputs.name
output storage string = storage.name
