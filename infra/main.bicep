// HR Policy Assistant — Azure infrastructure (single resource group).
//
//   az group create -n rg-hr-assistant -l swedencentral
//   az deployment group create -g rg-hr-assistant -f infra/main.bicep \
//       -p pseudonymizationKey=$(openssl rand -base64 32)
//
// Every service-to-service call uses managed identities + RBAC; local auth (keys) is disabled
// wherever the service allows it.

targetScope = 'resourceGroup'

@description('Region for all resources. Pick one where both the chat model and text-embedding-3-small are available.')
param location string = resourceGroup().location

@minLength(3)
@maxLength(12)
param namePrefix string = 'hrassist'

@description('Chat model and version available in your region (check `az cognitiveservices model list`).')
param chatModelName string = 'gpt-5.4-mini'
param chatModelVersion string = '2026-03-17'
param chatCapacityK int = 50

@allowed(['DataZoneStandard', 'GlobalStandard'])
@description('DataZoneStandard keeps inference inside the EU/US data zone of the resource region (GDPR-friendly); GlobalStandard may process anywhere but has wider model availability.')
param chatDeploymentType string = 'DataZoneStandard'

param embeddingModelName string = 'text-embedding-3-small'
param embeddingModelVersion string = '1'
param embeddingCapacityK int = 120

@allowed(['free', 'basic'])
@description('free = $0 but no semantic ranker (set Rag__Mode=Hybrid). basic = semantic ranker available.')
param searchSku string = 'basic'

@description('Container image for the API. The placeholder lets the first deployment succeed before you push your image.')
param apiImage string = 'mcr.microsoft.com/dotnet/samples:aspnetapp'

@secure()
@description('Base64, >= 32 bytes. Used to HMAC user ids (pseudonymisation).')
param pseudonymizationKey string

@description('Static Web Apps is offered in a limited set of regions.')
@allowed(['westeurope', 'eastus2', 'centralus', 'westus2', 'eastasia'])
param staticWebAppLocation string = 'westeurope'

@description('Origins allowed by CORS (the Static Web App URL is added automatically).')
param extraAllowedOrigins array = []

@description('Entra tenant ids (tid) allowed to sign in. Defaults to the tenant you deploy from.')
param allowedTenantIds array = [tenant().tenantId]

@description('Audience (App ID URI) of the API app registration.')
param apiAudience string = 'api://hr-policy-assistant'

var suffix = take(uniqueString(resourceGroup().id), 6)
var name = '${namePrefix}-${suffix}'
var compactName = toLower(replace('${namePrefix}${suffix}', '-', ''))
var queueName = 'ingest-documents'
var maxDeliveryCount = 5

// ---------- Observability ----------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${name}'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${name}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
    DisableLocalAuth: false
  }
}

// ---------- Storage (PDFs + Functions host) ----------

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'st${compactName}'
  location: location
  sku: { name: 'Standard_LRS' }
  kind: 'StorageV2'
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    deleteRetentionPolicy: { enabled: true, days: 7 }
  }
}

resource policiesContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'policies'
}

resource deploymentContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'function-deployments'
}

// ---------- Service Bus (Basic: queues + DLQ are all we need; the consumer is idempotent) ----------

resource serviceBus 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' = {
  name: 'sb-${name}'
  location: location
  sku: { name: 'Basic', tier: 'Basic' }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
  }
}

resource ingestQueue 'Microsoft.ServiceBus/namespaces/queues@2022-10-01-preview' = {
  parent: serviceBus
  name: queueName
  properties: {
    maxDeliveryCount: maxDeliveryCount
    lockDuration: 'PT5M'
    defaultMessageTimeToLive: 'P7D'
    deadLetteringOnMessageExpiration: true
  }
}

// ---------- AI services ----------

resource openAi 'Microsoft.CognitiveServices/accounts@2024-10-01' = {
  name: 'oai-${name}'
  location: location
  kind: 'OpenAI'
  sku: { name: 'S0' }
  properties: {
    customSubDomainName: 'oai-${name}'
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}

resource chatDeployment 'Microsoft.CognitiveServices/accounts/deployments@2024-10-01' = {
  parent: openAi
  name: 'chat'
  sku: { name: chatDeploymentType, capacity: chatCapacityK }
  properties: {
    model: { format: 'OpenAI', name: chatModelName, version: chatModelVersion }
  }
}

resource embeddingDeployment 'Microsoft.CognitiveServices/accounts/deployments@2024-10-01' = {
  parent: openAi
  name: 'embedding'
  sku: { name: 'Standard', capacity: embeddingCapacityK } // regional: processed in the resource region
  properties: {
    model: { format: 'OpenAI', name: embeddingModelName, version: embeddingModelVersion }
  }
  dependsOn: [chatDeployment] // deployments on one account must be created sequentially
}

resource docIntel 'Microsoft.CognitiveServices/accounts@2024-10-01' = {
  name: 'di-${name}'
  location: location
  kind: 'FormRecognizer'
  sku: { name: 'S0' }
  properties: {
    customSubDomainName: 'di-${name}'
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}

resource search 'Microsoft.Search/searchServices@2023-11-01' = {
  name: 'srch-${name}'
  location: location
  sku: { name: searchSku }
  properties: {
    replicaCount: 1
    partitionCount: 1
    semanticSearch: searchSku == 'free' ? 'disabled' : 'free' // 'free' plan = 1,000 semantic queries / month
    disableLocalAuth: true
    publicNetworkAccess: 'enabled'
  }
}

// ---------- PostgreSQL (Entra auth only) ----------

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: 'psql-${name}'
  location: location
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }
  properties: {
    version: '16'
    storage: { storageSizeGB: 32, autoGrow: 'Disabled' }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: tenant().tenantId
    }
    network: { publicNetworkAccess: 'Enabled' }
  }
}

resource postgresDb 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: postgres
  name: 'hrassistant'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

resource postgresAllowAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: postgres
  name: 'AllowAzureServices'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

// ---------- API: Azure Container Apps (scale to zero) ----------

resource acaEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${name}'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

resource web 'Microsoft.Web/staticSites@2024-04-01' = {
  name: 'swa-${name}'
  location: staticWebAppLocation
  sku: { name: 'Free', tier: 'Free' }
  properties: {}
}

// Loops need values known when the deployment starts, so the Static Web App origin (known only after it is
// created) is index 0 and the extra origins from the parameter follow it.
var extraCorsSettings = [for (origin, i) in extraAllowedOrigins: { name: 'Cors__AllowedOrigins__${i + 1}', value: origin }]
var allowedTenantSettings = [for (tid, i) in allowedTenantIds: { name: 'Auth__AllowedTenants__${i}', value: tid }]

var sharedSettings = [
  { name: 'Azure__OpenAI__Endpoint', value: openAi.properties.endpoint }
  { name: 'Azure__OpenAI__ChatDeployment', value: chatDeployment.name }
  { name: 'Azure__OpenAI__EmbeddingDeployment', value: embeddingDeployment.name }
  { name: 'Azure__Search__Endpoint', value: 'https://${search.name}.search.windows.net' }
  { name: 'Azure__DocumentIntelligence__Endpoint', value: docIntel.properties.endpoint }
  { name: 'Azure__Storage__BlobServiceUri', value: storage.properties.primaryEndpoints.blob }
  { name: 'Azure__ServiceBus__FullyQualifiedNamespace', value: '${serviceBus.name}.servicebus.windows.net' }
  { name: 'Ingestion__QueueName', value: queueName }
  { name: 'Ingestion__MaxDeliveryCount', value: string(maxDeliveryCount) }
  { name: 'Rag__Mode', value: searchSku == 'free' ? 'Hybrid' : 'HybridSemantic' }
  { name: 'Postgres__UseEntraAuth', value: 'true' }
  { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
]

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'ca-${name}-api'
  location: location
  identity: { type: 'SystemAssigned' }
  properties: {
    managedEnvironmentId: acaEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      secrets: [
        { name: 'pseudonymization-key', value: pseudonymizationKey }
      ]
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: concat(sharedSettings, extraCorsSettings, allowedTenantSettings, [
            // Entra user name of the managed identity = the app name (see administrators below).
            { name: 'ConnectionStrings__Postgres', value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${postgresDb.name};Username=ca-${name}-api;Ssl Mode=Require' }
            { name: 'Privacy__PseudonymizationKey', secretRef: 'pseudonymization-key' }
            { name: 'Auth__Mode', value: 'Jwt' }
            { name: 'Auth__Audience', value: apiAudience }
            { name: 'Cors__AllowedOrigins__0', value: 'https://${web.properties.defaultHostname}' }
          ])
          probes: [
            { type: 'Liveness', httpGet: { path: '/alive', port: 8080 }, periodSeconds: 30 }
            { type: 'Readiness', httpGet: { path: '/health', port: 8080 }, periodSeconds: 15 }
          ]
        }
      ]
      scale: { minReplicas: 0, maxReplicas: 3 }
    }
  }
}

// ---------- Ingestion: Azure Functions Flex Consumption ----------

resource functionPlan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'asp-${name}-func'
  location: location
  kind: 'functionapp'
  sku: { tier: 'FlexConsumption', name: 'FC1' }
  properties: { reserved: true }
}

resource functionApp 'Microsoft.Web/sites@2024-04-01' = {
  name: 'func-${name}'
  location: location
  kind: 'functionapp,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: functionPlan.id
    httpsOnly: true
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${storage.properties.primaryEndpoints.blob}${deploymentContainer.name}'
          authentication: { type: 'SystemAssignedIdentity' }
        }
      }
      scaleAndConcurrency: { maximumInstanceCount: 10, instanceMemoryMB: 2048 }
      runtime: { name: 'dotnet-isolated', version: '10.0' }
    }
    siteConfig: {
      appSettings: concat(sharedSettings, [
        { name: 'AzureWebJobsStorage__accountName', value: storage.name }
        { name: 'ServiceBus__fullyQualifiedNamespace', value: '${serviceBus.name}.servicebus.windows.net' }
        { name: 'ConnectionStrings__Postgres', value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${postgresDb.name};Username=func-${name};Ssl Mode=Require' }
      ])
    }
  }
}

// ---------- PostgreSQL Entra admins (managed identities). Sequential: the RP rejects parallel admin changes. ----------
// Pet-project shortcut: both identities are admins. In production create a dedicated role with
// least privilege via `pgaadauth_create_principal` and keep a human group as the only admin.

resource pgAdminApi 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = {
  parent: postgres
  name: api.identity.principalId
  properties: {
    principalType: 'ServicePrincipal'
    principalName: api.name
    tenantId: tenant().tenantId
  }
  dependsOn: [postgresDb, postgresAllowAzure]
}

resource pgAdminFunc 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = {
  parent: postgres
  name: functionApp.identity.principalId
  properties: {
    principalType: 'ServicePrincipal'
    principalName: functionApp.name
    tenantId: tenant().tenantId
  }
  dependsOn: [pgAdminApi]
}

// ---------- RBAC ----------

var roles = {
  blobDataContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  blobDataOwner: 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
  serviceBusSender: '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'
  serviceBusReceiver: '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0'
  searchIndexDataContributor: '8ebe5a00-799e-43f5-93ac-243d3dce84a7'
  searchServiceContributor: '7ca78c08-252a-4471-8644-bb5ff32d4ba0'
  cognitiveServicesOpenAIUser: '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'
  cognitiveServicesUser: 'a97b65f3-24c7-4388-baec-2e87135dc908'
}

// API: upload blobs, send messages, query + delete chunks, create the index, call OpenAI.
resource apiBlob 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, api.id, roles.blobDataContributor)
  properties: { principalId: api.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobDataContributor) }
}

resource apiSender 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: ingestQueue
  name: guid(ingestQueue.id, api.id, roles.serviceBusSender)
  properties: { principalId: api.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.serviceBusSender) }
}

resource apiSearchData 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: search
  name: guid(search.id, api.id, roles.searchIndexDataContributor)
  properties: { principalId: api.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataContributor) }
}

resource apiSearchService 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: search
  name: guid(search.id, api.id, roles.searchServiceContributor)
  properties: { principalId: api.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchServiceContributor) }
}

resource apiOpenAi 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: openAi
  name: guid(openAi.id, api.id, roles.cognitiveServicesOpenAIUser)
  properties: { principalId: api.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser) }
}

// Function: read blobs + host storage (Flex Consumption needs Blob Data Owner), receive messages,
// write chunks, call Document Intelligence and the embedding model.
resource funcBlob 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, functionApp.id, roles.blobDataOwner)
  properties: { principalId: functionApp.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobDataOwner) }
}

resource funcReceiver 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: ingestQueue
  name: guid(ingestQueue.id, functionApp.id, roles.serviceBusReceiver)
  properties: { principalId: functionApp.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.serviceBusReceiver) }
}

resource funcSearch 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: search
  name: guid(search.id, functionApp.id, roles.searchIndexDataContributor)
  properties: { principalId: functionApp.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataContributor) }
}

resource funcOpenAi 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: openAi
  name: guid(openAi.id, functionApp.id, roles.cognitiveServicesOpenAIUser)
  properties: { principalId: functionApp.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser) }
}

resource funcDocIntel 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: docIntel
  name: guid(docIntel.id, functionApp.id, roles.cognitiveServicesUser)
  properties: { principalId: functionApp.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesUser) }
}

output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}'
output webUrl string = 'https://${web.properties.defaultHostname}'
output functionAppName string = functionApp.name
output searchEndpoint string = 'https://${search.name}.search.windows.net'
