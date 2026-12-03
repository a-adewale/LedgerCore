param name string
param environmentName string
param image string
param registryServer string
param pullIdentityId string
param location string
param oidcAuthority string
param oidcAudience string
param oidcClientId string
param oidcScope string
param oidcRequiredScope string
@secure()
param connection string

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' existing = {
  name: environmentName
}

resource app 'Microsoft.App/containerApps@2025-01-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${pullIdentityId}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        allowInsecure: false
        targetPort: 8080
      }
      registries: [
        {
          server: registryServer
          identity: pullIdentityId
        }
      ]
      secrets: [
        {
          name: 'ledger-connection'
          value: connection
        }
      ]
    }
    template: {
      scale: {
        minReplicas: 1
        maxReplicas: 3
      }
      containers: [
        {
          name: 'ledgercore'
          image: image
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'ConnectionStrings__Ledger', secretRef: 'ledger-connection' }
            { name: 'Oidc__Authority', value: oidcAuthority }
            { name: 'Oidc__Audience', value: oidcAudience }
            { name: 'Oidc__ClientId', value: oidcClientId }
            { name: 'Oidc__Scope', value: oidcScope }
            { name: 'Oidc__RequiredScope', value: oidcRequiredScope }
          ]
          probes: [
            {
              type: 'Readiness'
              httpGet: { path: '/health', port: 8080 }
              initialDelaySeconds: 3
              periodSeconds: 10
            }
          ]
        }
      ]
    }
  }
}

output url string = 'https://${app.properties.configuration.ingress.fqdn}'
