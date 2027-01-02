param name string
param serviceName string
param location string
param tags object
param environmentId string
param registryServer string
param identityId string
param image string
@secure()
param apiKey string
param publicUrl string
@description('0 stops the app when idle; 1 keeps one warm replica.')
param minReplicas int

resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: name
  location: location
  tags: union(tags, { 'azd-service-name': serviceName })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identityId}': {} }
  }
  properties: {
    managedEnvironmentId: environmentId
    configuration: {
      ingress: { external: true, targetPort: 8080, transport: 'auto' }
      registries: [{ server: registryServer, identity: identityId }]
      secrets: [{ name: 'api-key', value: apiKey }]
    }
    template: {
      containers: [
        {
          name: 'main'
          image: image
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'API_KEY', secretRef: 'api-key' }
            { name: 'PUBLIC_URL', value: publicUrl }
          ]
        }
      ]
      scale: { minReplicas: minReplicas, maxReplicas: 1 }
    }
  }
}

output url string = 'https://${app.properties.configuration.ingress.fqdn}'
