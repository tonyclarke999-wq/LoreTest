@description('Azure region for all resources')
param location string = resourceGroup().location

@description('Azure region for Azure SQL Server (override if primary region restricts SQL provisioning)')
param sqlLocation string = 'swedencentral'

@description('Base prefix used to name Azure resources (lowercase alphanumeric, 3-12 chars)')
@minLength(3)
@maxLength(12)
param appPrefix string = 'loretest'

@description('Container image to deploy (same image used for Standalone Docker)')
param containerImage string = 'ghcr.io/tonyclarke999-wq/loretest:main'

@description('Azure SQL Server administrator login')
param sqlAdminLogin string = 'loretestadmin'

@secure()
@description('Azure SQL Server administrator password')
param sqlAdminPassword string

@secure()
@description('Strong 32+ character JWT signing secret')
param jwtSecret string

@description('Enable optional Azure Key Vault provisioning')
param enableKeyVault bool = false

@description('Optional Entra ID Tenant ID for SSO')
param entraTenantId string = ''

@description('Optional Entra ID Client ID for SSO')
param entraClientId string = ''

@secure()
@description('Optional Entra ID Client Secret for SSO')
param entraClientSecret string = ''

var uniqueSuffix = uniqueString(resourceGroup().id)
var logAnalyticsName = '${appPrefix}-logs-${uniqueSuffix}'
var containerAppEnvName = '${appPrefix}-env-${uniqueSuffix}'
var containerAppName = '${appPrefix}-app'
var sqlServerName = '${appPrefix}-sql-${uniqueString(resourceGroup().id, sqlLocation)}'
var sqlDbName = 'loretest'
var storageAccountName = toLower(take('${appPrefix}st${uniqueSuffix}', 24))
var keyVaultName = take('${appPrefix}-kv-${uniqueSuffix}', 24)
var blobContainerName = 'bug-attachments'
var entraEnabled = !empty(entraTenantId) && !empty(entraClientId) && !empty(entraClientSecret)

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource containerAppEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: containerAppEnvName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
  }
}

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    allowBlobPublicAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storageAccount
  name: 'default'
}

resource attachmentsContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: blobContainerName
  properties: {
    publicAccess: 'None'
  }
}

resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: sqlServerName
  location: sqlLocation
  properties: {
    administratorLogin: sqlAdminLogin
    administratorLoginPassword: sqlAdminPassword
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

resource allowAzureServices 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

// Azure SQL Always-Free offer (Serverless GP_S_Gen5_2 with free limit + AutoPause)
resource sqlDatabase 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: sqlDbName
  location: sqlLocation
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: {
    autoPauseDelay: 60
    minCapacity: json('0.5')
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
  }
}

resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = if (enableKeyVault) {
  name: keyVaultName
  location: location
  properties: {
    sku: {
      family: 'A'
      name: 'standard'
    }
    tenantId: subscription().tenantId
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

var sqlConnectionString = 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Initial Catalog=${sqlDbName};Persist Security Info=False;User ID=${sqlAdminLogin};Password=${sqlAdminPassword};MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'
var storageConnectionString = 'DefaultEndpointsProtocol=https;AccountName=${storageAccount.name};AccountKey=${storageAccount.listKeys().keys[0].value};EndpointSuffix=${environment().suffixes.storage}'

resource containerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: containerAppName
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    managedEnvironmentId: containerAppEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      secrets: [
        {
          name: 'db-connection-string'
          value: sqlConnectionString
        }
        {
          name: 'blob-connection-string'
          value: storageConnectionString
        }
        {
          name: 'jwt-secret'
          value: jwtSecret
        }
        {
          name: 'entra-client-secret'
          value: empty(entraClientSecret) ? 'unused' : entraClientSecret
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'loretest'
          image: containerImage
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'Production'
            }
            {
              name: 'ASPNETCORE_URLS'
              value: 'http://+:8080'
            }
            {
              name: 'Hosting__BehindReverseProxy'
              value: 'true'
            }
            {
              name: 'Hosting__DisableHttpsRedirection'
              value: 'true'
            }
            {
              name: 'Database__Provider'
              value: 'SqlServer'
            }
            {
              name: 'ConnectionStrings__DefaultConnection'
              secretRef: 'db-connection-string'
            }
            {
              name: 'Storage__Provider'
              value: 'AzureBlob'
            }
            {
              name: 'Storage__AzureBlob__ConnectionString'
              secretRef: 'blob-connection-string'
            }
            {
              name: 'Storage__AzureBlob__ContainerName'
              value: blobContainerName
            }
            {
              name: 'Jwt__Secret'
              secretRef: 'jwt-secret'
            }
            {
              name: 'Azure__KeyVaultUri'
              value: enableKeyVault ? keyVault.properties.vaultUri : ''
            }
            {
              name: 'Authentication__EntraId__Enabled'
              value: entraEnabled ? 'true' : 'false'
            }
            {
              name: 'Authentication__EntraId__TenantId'
              value: entraTenantId
            }
            {
              name: 'Authentication__EntraId__ClientId'
              value: entraClientId
            }
            {
              name: 'Authentication__EntraId__ClientSecret'
              secretRef: 'entra-client-secret'
            }
          ]
          probes: [
            {
              type: 'Liveness'
              httpGet: {
                path: '/health'
                port: 8080
              }
              initialDelaySeconds: 15
              periodSeconds: 30
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/health'
                port: 8080
              }
              initialDelaySeconds: 10
              periodSeconds: 10
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
}

// Grant Container App Managed Identity "Key Vault Secrets User" when Key Vault is enabled
var keyVaultSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'
resource kvRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (enableKeyVault) {
  name: guid(keyVault.id, containerApp.id, keyVaultSecretsUserRoleId)
  scope: keyVault
  properties: {
    principalId: containerApp.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRoleId)
  }
}

output appUrl string = 'https://${containerApp.properties.configuration.ingress.fqdn}'
output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output storageAccountName string = storageAccount.name
output keyVaultUri string = enableKeyVault ? keyVault.properties.vaultUri : ''
