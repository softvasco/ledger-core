// The three apps. Needs platform.bicep, the images in its registry, the secrets in its vault and the API's database user.
param location string = resourceGroup().location

@description('The same value platform.bicep got.')
@minLength(3)
@maxLength(12)
param name string = 'ledger'

@description('Release to run. All three images carry the same version.')
param version string

@description('The OpenID Connect provider that signs people in and issues tokens for the API.')
param authority string

param apiAudience string = 'ledger-api'
param adminClientId string = 'ledger-admin'

@description('Where finished transfers are posted.')
param webhookUrl string

var unique = '${name}${uniqueString(resourceGroup().id)}'
var port = 8080

resource environment 'Microsoft.App/managedEnvironments@2025-07-01' existing = {
  name: '${name}-env'
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' existing = {
  name: unique
}

resource vault 'Microsoft.KeyVault/vaults@2026-02-01' existing = {
  name: take('${name}-${uniqueString(resourceGroup().id)}', 24)
}

resource storage 'Microsoft.Storage/storageAccounts@2025-08-01' existing = {
  name: take(unique, 24)
}

resource sql 'Microsoft.Sql/servers@2025-01-01' existing = {
  name: unique
}

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: '${name}-api'
}

resource adminIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: '${name}-admin'
}

resource functionsIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: '${name}-functions'
}

var busNamespace = '${unique}.servicebus.windows.net'

resource api 'Microsoft.App/containerApps@2025-07-01' = {
  name: '${name}-api'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${apiIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      ingress: { external: true, targetPort: port }
      registries: [{ server: registry.properties.loginServer, identity: apiIdentity.id }]
    }
    template: {
      containers: [
        {
          name: 'api'
          image: '${registry.properties.loginServer}/ledger-core-api:${version}'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            // with a user-assigned identity the SDK has to be told which one
            { name: 'AZURE_CLIENT_ID', value: apiIdentity.properties.clientId }
            { name: 'Storage__Provider', value: 'SqlServer' }
            {
              name: 'ConnectionStrings__Ledger'
              value: 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=ledger;Encrypt=True;Authentication=Active Directory Managed Identity;User Id=${apiIdentity.properties.clientId}'
            }
            { name: 'ConnectionStrings__ServiceBus', value: busNamespace }
            { name: 'Auth__Authority', value: authority }
            { name: 'Auth__Audience', value: apiAudience }
            { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
          ]
          probes: [
            { type: 'Startup', httpGet: { path: '/alive', port: port }, failureThreshold: 30, periodSeconds: 2 }
            { type: 'Liveness', httpGet: { path: '/alive', port: port } }
            { type: 'Readiness', httpGet: { path: '/health', port: port } }
          ]
        }
      ]
      // never zero: the outbox relay runs in here. Never two: the SQL Server read model takes one writer (ADR 13)
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

resource admin 'Microsoft.App/containerApps@2025-07-01' = {
  name: '${name}-admin'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${adminIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      ingress: { external: true, targetPort: port }
      registries: [{ server: registry.properties.loginServer, identity: adminIdentity.id }]
      secrets: [
        {
          name: 'oidc-client-secret'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/admin-oidc-client-secret'
          identity: adminIdentity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'admin'
          image: '${registry.properties.loginServer}/ledger-core-admin:${version}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'services__api__https__0', value: 'https://${api.properties.configuration.ingress.fqdn}' }
            { name: 'Oidc__Authority', value: authority }
            { name: 'Oidc__ClientId', value: adminClientId }
            { name: 'Oidc__ClientSecret', secretRef: 'oidc-client-secret' }
            // TLS ends at the ingress, and without this the sign-in redirect goes out as http
            { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
          ]
          probes: [
            { type: 'Liveness', httpGet: { path: '/alive', port: port } }
            { type: 'Readiness', httpGet: { path: '/health', port: port } }
          ]
        }
      ]
      // the keys behind the sign-in cookie live in the container, so a second one couldn't read them
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

resource functions 'Microsoft.App/containerApps@2025-07-01' = {
  name: '${name}-functions'
  location: location
  // makes the platform read the triggers and scale on them, so there is no rule for the subscription here
  kind: 'functionapp'
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${functionsIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      ingress: { external: true, targetPort: 80 }
      registries: [{ server: registry.properties.loginServer, identity: functionsIdentity.id }]
      secrets: [
        {
          name: 'webhook-secret'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/webhook-secret'
          identity: functionsIdentity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'functions'
          image: '${registry.properties.loginServer}/ledger-core-functions:${version}'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'AzureWebJobsStorage__accountName', value: storage.name }
            { name: 'AzureWebJobsStorage__credential', value: 'managedidentity' }
            { name: 'AzureWebJobsStorage__clientId', value: functionsIdentity.properties.clientId }
            { name: 'ServiceBus__fullyQualifiedNamespace', value: busNamespace }
            { name: 'ServiceBus__credential', value: 'managedidentity' }
            { name: 'ServiceBus__clientId', value: functionsIdentity.properties.clientId }
            // the key for the replay endpoint ends up in the vault, where a person can read it
            { name: 'AzureWebJobsSecretStorageType', value: 'keyvault' }
            { name: 'AzureWebJobsSecretStorageKeyVaultUri', value: vault.properties.vaultUri }
            { name: 'AzureWebJobsSecretStorageKeyVaultClientId', value: functionsIdentity.properties.clientId }
            { name: 'Webhooks__Url', value: webhookUrl }
            { name: 'Webhooks__Secret', secretRef: 'webhook-secret' }
          ]
        }
      ]
      scale: { minReplicas: 0, maxReplicas: 5 }
    }
  }
}

output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}'
output adminUrl string = 'https://${admin.properties.configuration.ingress.fqdn}'
output functionsUrl string = 'https://${functions.properties.configuration.ingress.fqdn}'
