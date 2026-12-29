// Keeps the image azd deployed when the infrastructure is provisioned again.
param exists bool
param name string

resource existingApp 'Microsoft.App/containerApps@2024-03-01' existing = if (exists) {
  name: name
}

// Placeholder that listens on 8080 like the real services, until azd deploy pushes them.
output image string = exists ? existingApp!.properties.template.containers[0].image : 'mcr.microsoft.com/dotnet/samples:aspnetapp'
