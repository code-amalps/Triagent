// TokenGate Azure deployment: Container Apps (API + UI), Azure SQL, Azure Cache for Redis,
// Key Vault and Application Insights. This template is a demo topology, not a production
// blueprint: it uses a single region, public ingress, one SQL database and a Basic Redis tier.
targetScope = 'resourceGroup'

@description('Azure region for every resource.')
param location string = resourceGroup().location

@description('Short prefix for resource names.')
@minLength(3)
@maxLength(16)
param namePrefix string = 'tokengate'

@description('Container image for the API.')
param imageApi string = 'ghcr.io/code-amalps/tokengate-api:latest'

@description('Container image for the Angular dashboard.')
param imageUi string = 'ghcr.io/code-amalps/tokengate-ui:latest'

@description('SQL administrator password. Use a long random value.')
@secure()
param sqlAdminPassword string

@description('Bootstrap tenant gateway key (tg_...). Shown once in the deployment output.')
@secure()
param tenantKey string

@description('Bootstrap admin key (tg_admin_...). Shown once in the deployment output.')
@secure()
param adminKey string

@description('HMAC secret used to hash user identifiers before storage.')
@secure()
param userHashSecret string

@description('OpenAI-compatible API key. Leave empty to keep the mock deployments only.')
@secure()
param openAiApiKey string = ''

@description('OpenAI-compatible base URL used by the openai-compatible provider.')
param openAiBaseUrl string = 'https://api.openai.com/v1'

@description('Bootstrap tenant id.')
param tenantId string = '01JDEV0000000000000000000'

@description('Minimum API replicas.')
@minValue(1)
@maxValue(10)
param minReplicas int = 1

@description('Maximum API replicas.')
@minValue(1)
@maxValue(30)
param maxReplicas int = 5

@description('Redis SKU name: Basic, Standard or Premium.')
param redisSku string = 'Basic'

@description('Redis capacity for the chosen SKU.')
param redisCapacity int = 0

@description('Email address for gateway health alerts. Leave empty to keep alerts in the portal only.')
param alertEmail string = ''

@description('Enable evaluation of the SLO alert rules.')
param alertsEnabled bool = true

var suffix = uniqueString(resourceGroup().id)
var apiName = take('${namePrefix}-api-${suffix}', 32)
var uiName = take('${namePrefix}-ui-${suffix}', 32)
var environmentName = take('${namePrefix}-env-${suffix}', 32)
var workspaceName = take('${namePrefix}-logs-${suffix}', 63)
var insightsName = take('${namePrefix}-ai-${suffix}', 63)
var vaultName = take('${namePrefix}kv${suffix}', 24)
var sqlName = take('${namePrefix}-sql-${suffix}', 63)
var redisName = take('${namePrefix}-redis-${suffix}', 63)
var identityName = take('${namePrefix}-id-${suffix}', 63)

var sqlConnectionString = 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${database.name};User ID=${sql.properties.administratorLogin};Password=${sqlAdminPassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'
var redisConnectionString = '${redis.properties.hostName}:6380,password=${redis.listKeys().primaryKey},ssl=True,abortConnect=false'

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: workspaceName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: insightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: vaultName
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    publicNetworkAccess: 'Enabled'
  }
}

resource sqlSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'sql-connection'
  properties: {
    value: sqlConnectionString
  }
}

resource redisSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'redis-connection'
  properties: {
    value: redisConnectionString
  }
}

resource tenantKeySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'tenant-key'
  properties: {
    value: tenantKey
  }
}

resource adminKeySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'admin-key'
  properties: {
    value: adminKey
  }
}

resource userHashSecretResource 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'user-hash-secret'
  properties: {
    value: userHashSecret
  }
}

resource insightsSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'appinsights-connection'
  properties: {
    value: insights.properties.ConnectionString
  }
}

resource openAiKeySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'openai-key'
  properties: {
    value: empty(openAiApiKey) ? 'unused' : openAiApiKey
  }
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: identityName
  location: location
}

// Lets the API read its secrets through the user-assigned managed identity.
resource keyVaultSecretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identity.id, 'kv-secrets-user')
  scope: vault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource sql 'Microsoft.Sql/servers@2021-11-01' = {
  name: sqlName
  location: location
  properties: {
    administratorLogin: 'tokengateadmin'
    administratorLoginPassword: sqlAdminPassword
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

resource database 'Microsoft.Sql/servers/databases@2021-11-01' = {
  parent: sql
  name: 'tokengate'
  location: location
  sku: {
    name: 'GP_S_Gen5_1'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 1
  }
  properties: {
    minCapacity: json('0.5')
    autoPauseDelay: 60
    zoneRedundant: false
  }
}

// The API runs on Container Apps, whose outbound addresses are not fixed. For the demo the
// Azure-services firewall rule is enabled; production should use a private endpoint.
resource sqlFirewall 'Microsoft.Sql/servers/firewallRules@2021-11-01' = {
  parent: sql
  name: 'AllowAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource redis 'Microsoft.Cache/redis@2023-08-01' = {
  name: redisName
  location: location
  properties: {
    sku: {
      name: redisSku
      family: 'C'
      capacity: redisCapacity
    }
    enableNonSslPort: false
    minimumTlsVersion: '1.2'
    redisConfiguration: {
      'maxmemory-policy': 'allkeys-lru'
    }
  }
}

resource containerEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: workspace.properties.customerId
        sharedKey: workspace.listKeys().primarySharedKey
      }
    }
  }
}

resource apiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: apiName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  dependsOn: [
    sqlSecret
    redisSecret
    tenantKeySecret
    adminKeySecret
    userHashSecretResource
    insightsSecret
    openAiKeySecret
    keyVaultSecretsUser
  ]
  properties: {
    managedEnvironmentId: containerEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        allowInsecure: false
        traffic: [
          {
            latestRevision: true
            weight: 100
          }
        ]
      }
      secrets: [
        {
          name: 'sql-connection'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/sql-connection'
          identity: identity.id
        }
        {
          name: 'redis-connection'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/redis-connection'
          identity: identity.id
        }
        {
          name: 'tenant-key'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/tenant-key'
          identity: identity.id
        }
        {
          name: 'admin-key'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/admin-key'
          identity: identity.id
        }
        {
          name: 'user-hash-secret'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/user-hash-secret'
          identity: identity.id
        }
        {
          name: 'appinsights-connection'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/appinsights-connection'
          identity: identity.id
        }
        {
          name: 'openai-key'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/openai-key'
          identity: identity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'api'
          image: imageApi
          resources: {
            cpu: json('1.0')
            memory: '2Gi'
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
              name: 'Database__Provider'
              value: 'SqlServer'
            }
            {
              name: 'Database__ConnectionString'
              secretRef: 'sql-connection'
            }
            {
              name: 'Database__AutoMigrate'
              value: 'true'
            }
            {
              name: 'Redis__Enabled'
              value: 'true'
            }
            {
              name: 'Redis__ConnectionString'
              secretRef: 'redis-connection'
            }
            {
              name: 'Cache__Provider'
              value: 'Redis'
            }
            {
              name: 'Auth__DevTenantKey'
              secretRef: 'tenant-key'
            }
            {
              name: 'Auth__DevAdminKey'
              secretRef: 'admin-key'
            }
            {
              name: 'Auth__DevTenantId'
              value: tenantId
            }
            {
              name: 'Auth__DevTenantName'
              value: 'Demo'
            }
            {
              name: 'Auth__UserHashSecret'
              secretRef: 'user-hash-secret'
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              secretRef: 'appinsights-connection'
            }
            {
              name: 'Providers__OpenAICompat__BaseUrl'
              value: openAiBaseUrl
            }
            {
              name: 'Providers__OpenAICompat__ApiKey'
              secretRef: 'openai-key'
            }
          ]
          probes: [
            {
              type: 'liveness'
              httpGet: {
                path: '/healthz'
                port: 8080
              }
              initialDelaySeconds: 10
              periodSeconds: 15
              failureThreshold: 3
            }
            {
              type: 'readiness'
              httpGet: {
                path: '/readyz'
                port: 8080
              }
              initialDelaySeconds: 10
              periodSeconds: 10
              failureThreshold: 3
            }
            {
              type: 'startup'
              httpGet: {
                path: '/healthz'
                port: 8080
              }
              initialDelaySeconds: 5
              periodSeconds: 5
              failureThreshold: 30
            }
          ]
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        rules: [
          {
            name: 'http'
            http: {
              metadata: {
                concurrentRequests: '50'
              }
            }
          }
        ]
      }
    }
  }
}

resource uiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: uiName
  location: location
  properties: {
    managedEnvironmentId: containerEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        allowInsecure: false
        traffic: [
          {
            latestRevision: true
            weight: 100
          }
        ]
      }
    }
    template: {
      containers: [
        {
          name: 'ui'
          image: imageUi
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [
            {
              name: 'API_HOST'
              value: apiApp.name
            }
          ]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 3
      }
    }
  }
}

// ---------------------------------------------------------------------------------------------
// SLO alert rules. Queries run against the workspace-based Application Insights tables
// (AppRequests / AppTraces) and the Container Apps system log table. Thresholds match
// docs/SLO.md and are intentionally conservative for a demo topology.
// ---------------------------------------------------------------------------------------------

resource actionGroup 'Microsoft.Insights/actionGroups@2023-09-01-preview' = {
  name: take('${namePrefix}-ag-${suffix}', 64)
  location: 'Global'
  properties: {
    groupShortName: take('tg-${suffix}', 12)
    enabled: true
    emailReceivers: empty(alertEmail) ? [] : [
      {
        name: 'gateway-oncall'
        emailAddress: alertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

var actionGroupIds = [actionGroup.id]

resource errorRateAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: take('${namePrefix}-5xx-rate-${suffix}', 260)
  location: location
  properties: {
    displayName: 'TokenGate 5xx rate above 5%'
    description: 'Server-side failure ratio over five minutes. Client 4xx responses are excluded.'
    severity: 1
    enabled: alertsEnabled
    evaluationFrequency: 'PT1M'
    windowSize: 'PT5M'
    scopes: [insights.id]
    autoMitigate: true
    actions: {
      actionGroups: actionGroupIds
    }
    criteria: {
      allOf: [
        {
          query: 'AppRequests | where TimeGenerated > ago(5m) | summarize total = count(), failed = countif(Success == false and ResultCode !startswith "4") | extend ratio = failed * 100.0 / max(total, 1) | project ratio'
          metricMeasureColumn: 'ratio'
          timeAggregation: 'Average'
          operator: 'GreaterThan'
          threshold: 5
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
          dimensions: []
        }
      ]
    }
  }
}

resource latencyAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: take('${namePrefix}-p95-latency-${suffix}', 260)
  location: location
  properties: {
    displayName: 'TokenGate p95 latency above 15s'
    description: 'End-to-end p95 request duration over fifteen minutes. Provider latency is included.'
    severity: 2
    enabled: alertsEnabled
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    scopes: [insights.id]
    autoMitigate: true
    actions: {
      actionGroups: actionGroupIds
    }
    criteria: {
      allOf: [
        {
          query: 'AppRequests | where TimeGenerated > ago(15m) | summarize p95 = percentile(DurationMs, 95) | project p95'
          metricMeasureColumn: 'p95'
          timeAggregation: 'Average'
          operator: 'GreaterThan'
          threshold: 15000
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
          dimensions: []
        }
      ]
    }
  }
}

resource meteringDropAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: take('${namePrefix}-metering-drops-${suffix}', 260)
  location: location
  properties: {
    displayName: 'TokenGate dropped metering rows'
    description: 'The asynchronous writer dropped request records because a database write failed.'
    severity: 2
    enabled: alertsEnabled
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    scopes: [insights.id]
    autoMitigate: true
    actions: {
      actionGroups: actionGroupIds
    }
    criteria: {
      allOf: [
        {
          query: 'AppTraces | where TimeGenerated > ago(15m) | where Message contains "Dropped" and Message contains "request records" | summarize drops = count() | project drops'
          metricMeasureColumn: 'drops'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
          dimensions: []
        }
      ]
    }
  }
}

resource readinessAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: take('${namePrefix}-probe-failures-${suffix}', 260)
  location: location
  properties: {
    displayName: 'TokenGate readiness probe failing'
    description: 'More than three Container Apps probe failures in fifteen minutes.'
    severity: 2
    enabled: alertsEnabled
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    scopes: [workspace.id]
    autoMitigate: true
    actions: {
      actionGroups: actionGroupIds
    }
    criteria: {
      allOf: [
        {
          query: 'ContainerAppSystemLogs_CL | where TimeGenerated > ago(15m) | where Reason_s == "ProbeFailed" | summarize failures = count() | project failures'
          metricMeasureColumn: 'failures'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 3
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
          dimensions: []
        }
      ]
    }
  }
}

output apiUrl string = 'https://${apiApp.properties.configuration.ingress.fqdn}'
output dashboardUrl string = 'https://${uiApp.properties.configuration.ingress.fqdn}'
output sqlServer string = sql.properties.fullyQualifiedDomainName
output redisHost string = redis.properties.hostName
output keyVaultName string = vault.name
output applicationInsightsName string = insights.name
output actionGroupName string = actionGroup.name
output tenantId string = tenantId
