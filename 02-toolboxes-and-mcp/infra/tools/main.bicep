// Tools layer: the inventory MCP server and the orders API on Azure Container Apps.
// The Foundry layer (resource, project, model, monitoring) comes from the microsoft.foundry provider.
targetScope = 'resourceGroup'

param environmentName string
param location string = resourceGroup().location
@secure()
param inventoryApiKey string
@secure()
param ordersApiKey string
@description('Set by azd after the first deploy, so provision keeps the deployed image.')
param inventoryMcpExists string = 'false'
param ordersApiExists string = 'false'

var token = uniqueString(subscription().id, resourceGroup().id, environmentName)
var tags = { 'azd-env-name': environmentName }

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'crtools${token}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource pullIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-tools-${token}'
  location: location
  tags: tags
}

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, pullIdentity.id, 'AcrPull')
  scope: registry
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
    principalId: pullIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Own workspace for the container logs, so this layer does not depend on the Foundry layer's outputs.
resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-tools-${token}'
  location: location
  tags: tags
  properties: { sku: { name: 'PerGB2018' }, retentionInDays: 30 }
}

resource appsEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-tools-${token}'
  location: location
  tags: tags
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

module inventoryImage 'modules/current-image.bicep' = {
  name: 'inventory-image'
  params: { exists: toLower(inventoryMcpExists) == 'true', name: 'ca-inventory-mcp-${token}' }
}

module ordersImage 'modules/current-image.bicep' = {
  name: 'orders-image'
  params: { exists: toLower(ordersApiExists) == 'true', name: 'ca-orders-api-${token}' }
}

module inventoryApp 'modules/tool-app.bicep' = {
  name: 'inventory-mcp'
  dependsOn: [acrPull]
  params: {
    name: 'ca-inventory-mcp-${token}'
    serviceName: 'inventory-mcp'
    location: location
    tags: tags
    environmentId: appsEnv.id
    registryServer: registry.properties.loginServer
    identityId: pullIdentity.id
    image: inventoryImage.outputs.image
    apiKey: inventoryApiKey
    publicUrl: 'https://ca-inventory-mcp-${token}.${appsEnv.properties.defaultDomain}'
    // Keep one warm replica: the agent waits for this server's tool list at startup, and a cold start can time out.
    minReplicas: 1
  }
}

module ordersApp 'modules/tool-app.bicep' = {
  name: 'orders-api'
  dependsOn: [acrPull]
  params: {
    name: 'ca-orders-api-${token}'
    serviceName: 'orders-api'
    location: location
    tags: tags
    environmentId: appsEnv.id
    registryServer: registry.properties.loginServer
    identityId: pullIdentity.id
    image: ordersImage.outputs.image
    apiKey: ordersApiKey
    publicUrl: 'https://ca-orders-api-${token}.${appsEnv.properties.defaultDomain}'
    // Stop when idle: it is only called on demand. Draft orders live in memory, so they reset to the seed data.
    minReplicas: 0
  }
}

output TOOLS_REGISTRY_ENDPOINT string = registry.properties.loginServer
output INVENTORY_MCP_URL string = '${inventoryApp.outputs.url}/mcp'
output ORDERS_API_URL string = ordersApp.outputs.url
