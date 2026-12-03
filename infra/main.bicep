// GuestFlow infrastructure. Every resource uses a free tier or a free allowance where one exists.
// No connection strings or keys: the web app and the function app share one user-assigned managed
// identity, granted exactly the roles it needs. The only secrets (LLM API key, staff access key)
// live in Key Vault and reach the apps as Key Vault references.

targetScope = 'resourceGroup'

@description('Short name used in every resource name.')
param name string = 'guestflow'

param location string = resourceGroup().location

@description('Entra object id of the person deploying. Becomes SQL admin and Key Vault secrets officer.')
param adminObjectId string

@description('Entra login (UPN) of the same person, shown as SQL admin.')
param adminLogin string

@description('Database name. The SQL free offer allowance is per database (up to 10 per subscription).')
param databaseName string = name

var suffix = uniqueString(resourceGroup().id)
var tags = { app: name }

// ---------- identity ----------

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${name}'
  location: location
  tags: tags
}

// ---------- monitoring ----------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${name}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    workspaceCapping: { dailyQuotaGb: 1 } // hard stop well inside the free 5 GB/month
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${name}'
  location: location
  kind: 'web'
  tags: tags
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
    DisableLocalAuth: false
  }
}

// ---------- storage (guest photos + function runtime) ----------

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'st${name}${take(suffix, 8)}'
  location: location
  tags: tags
  sku: { name: 'Standard_LRS' }
  kind: 'StorageV2'
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false // identity only
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }

  resource blobs 'blobServices' = {
    name: 'default'

    resource photos 'containers' = { name: 'photos' }
    resource deployments 'containers' = { name: 'function-deployments' }
  }

  // Safety net for the retention job: photos are never kept longer than a year, even if a delete failed.
  resource lifecycle 'managementPolicies' = {
    name: 'default'
    properties: {
      policy: {
        rules: [
          {
            name: 'expire-photos'
            enabled: true
            type: 'Lifecycle'
            definition: {
              filters: { blobTypes: ['blockBlob'], prefixMatch: ['photos/'] }
              actions: { baseBlob: { delete: { daysAfterModificationGreaterThan: 365 } } }
            }
          }
        ]
      }
    }
  }
}

// ---------- messaging ----------

resource bus 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' = {
  name: 'sb-${name}-${take(suffix, 6)}'
  location: location
  tags: tags
  sku: { name: 'Basic', tier: 'Basic' }
  properties: {
    disableLocalAuth: true // no SAS keys, identity only
    minimumTlsVersion: '1.2'
  }

  // Scheduled messages: one escalation check per request when its claim window closes.
  resource escalation 'queues' = {
    name: 'escalation'
    properties: {
      maxDeliveryCount: 5
      lockDuration: 'PT1M'
      deadLetteringOnMessageExpiration: true
      defaultMessageTimeToLive: 'P1D'
    }
  }

  resource triage 'queues' = {
    name: 'triage'
    properties: {
      maxDeliveryCount: 5
      lockDuration: 'PT1M'
      deadLetteringOnMessageExpiration: true
      defaultMessageTimeToLive: 'P1D'
    }
  }
}

// ---------- database ----------

resource sql 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: 'sql-${name}-${take(suffix, 6)}'
  location: location
  tags: tags
  properties: {
    minimalTlsVersion: '1.2'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true // no SQL passwords exist
      login: adminLogin
      sid: adminObjectId
      principalType: 'User'
      tenantId: subscription().tenantId
    }
  }

  resource allowAzure 'firewallRules' = {
    name: 'AllowAzureServices'
    properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
  }

  // Azure SQL free offer: serverless, 100k vCore-seconds and 32 GB per month at no cost.
  // When the allowance is used up the database pauses until next month instead of billing.
  resource db 'databases' = {
    name: databaseName
    location: location
    tags: tags
    sku: { name: 'GP_S_Gen5', tier: 'GeneralPurpose', family: 'Gen5', capacity: 2 }
    properties: {
      useFreeLimit: true
      freeLimitExhaustionBehavior: 'AutoPause'
      autoPauseDelay: 60 // the only value the free offer accepts
      minCapacity: json('0.5')
      maxSizeBytes: 34359738368
    }
  }
}

// ---------- secrets ----------

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-${name}-${take(suffix, 6)}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

// ---------- compute ----------

resource webPlan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'asp-${name}-web'
  location: location
  tags: tags
  kind: 'linux'
  sku: { name: 'F1', tier: 'Free' }
  properties: { reserved: true }
}

var sqlConnection = 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${databaseName};Authentication=Active Directory Managed Identity;User Id=${identity.properties.clientId};Encrypt=True;Connect Timeout=60'

var sharedSettings = [
  { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: insights.properties.ConnectionString }
  { name: 'Azure__ClientId', value: identity.properties.clientId }
  { name: 'Azure__ServiceBusNamespace', value: '${bus.name}.servicebus.windows.net' }
  { name: 'Azure__BlobEndpoint', value: storage.properties.primaryEndpoints.blob }
  { name: 'Database__Provider', value: 'SqlServer' }
  { name: 'ConnectionStrings__GuestFlow', value: sqlConnection }
  { name: 'Anthropic__ApiKey', value: '@Microsoft.KeyVault(VaultName=${vault.name};SecretName=anthropic-api-key)' }
]

resource web 'Microsoft.Web/sites@2024-04-01' = {
  name: 'app-${name}-${take(suffix, 6)}'
  location: location
  tags: tags
  kind: 'app,linux'
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identity.id}': {} } }
  properties: {
    serverFarmId: webPlan.id
    httpsOnly: true
    keyVaultReferenceIdentity: identity.id
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      webSocketsEnabled: true // Blazor Server board
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      healthCheckPath: '/health'
      appSettings: concat(sharedSettings, [
        { name: 'Database__MigrateOnStartup', value: 'true' }
        { name: 'Staff__AccessKey', value: '@Microsoft.KeyVault(VaultName=${vault.name};SecretName=staff-access-key)' }
      ])
    }
  }
}

resource funcPlan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'asp-${name}-func'
  location: location
  tags: tags
  kind: 'functionapp'
  sku: { name: 'FC1', tier: 'FlexConsumption' }
  properties: { reserved: true }
}

resource func 'Microsoft.Web/sites@2024-04-01' = {
  name: 'func-${name}-${take(suffix, 6)}'
  location: location
  tags: tags
  kind: 'functionapp,linux'
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identity.id}': {} } }
  properties: {
    serverFarmId: funcPlan.id
    httpsOnly: true
    keyVaultReferenceIdentity: identity.id
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${storage.properties.primaryEndpoints.blob}function-deployments'
          authentication: { type: 'UserAssignedIdentity', userAssignedIdentityResourceId: identity.id }
        }
      }
      scaleAndConcurrency: { maximumInstanceCount: 40, instanceMemoryMB: 512 }
      runtime: { name: 'dotnet-isolated', version: '10.0' }
    }
    siteConfig: {
      minTlsVersion: '1.2'
      appSettings: concat(sharedSettings, [
        { name: 'AzureWebJobsStorage__accountName', value: storage.name }
        { name: 'AzureWebJobsStorage__credential', value: 'managedidentity' }
        { name: 'AzureWebJobsStorage__clientId', value: identity.properties.clientId }
        { name: 'ServiceBus__fullyQualifiedNamespace', value: '${bus.name}.servicebus.windows.net' }
        { name: 'ServiceBus__credential', value: 'managedidentity' }
        { name: 'ServiceBus__clientId', value: identity.properties.clientId }
      ])
    }
  }
}

// ---------- role assignments (least privilege) ----------

var roles = {
  blobDataOwner: 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
  serviceBusDataOwner: '090c5cfd-751d-490a-894a-3ce6f1109419'
  keyVaultSecretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
  keyVaultSecretsOfficer: 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
  monitoringMetricsPublisher: '3913510d-42f4-4e42-8a64-420c390055eb'
}

resource storageRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, identity.id, roles.blobDataOwner)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobDataOwner)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Data Owner rather than separate Sender/Receiver: the web app sends, the function app receives and
// the re-queue sweep sends, all with the same identity.
resource busRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: bus
  name: guid(bus.id, identity.id, roles.serviceBusDataOwner)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.serviceBusDataOwner)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource vaultRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, identity.id, roles.keyVaultSecretsUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsUser)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource vaultAdminRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, adminObjectId, roles.keyVaultSecretsOfficer)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsOfficer)
    principalId: adminObjectId
    principalType: 'User'
  }
}

resource metricsRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: insights
  name: guid(insights.id, identity.id, roles.monitoringMetricsPublisher)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.monitoringMetricsPublisher)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

output webUrl string = 'https://${web.properties.defaultHostName}'
output webName string = web.name
output functionName string = func.name
output sqlServer string = sql.properties.fullyQualifiedDomainName
output identityName string = identity.name
output vaultName string = vault.name
