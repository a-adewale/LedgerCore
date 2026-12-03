param name string
param environmentName string
param image string
param registryServer string
param pullIdentityId string
param location string
param bootstrapSubject string = ''
@secure()
param connection string

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' existing = {
  name: environmentName
}

resource job 'Microsoft.App/jobs@2025-01-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${pullIdentityId}': {}
    }
  }
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 300
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: [
        { server: registryServer, identity: pullIdentityId }
      ]
      secrets: [
        { name: 'ledger-migration-connection', value: connection }
      ]
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: image
          args: ['--migrate']
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'ConnectionStrings__Ledger', secretRef: 'ledger-migration-connection' }
            { name: 'Oidc__BootstrapSubject', value: bootstrapSubject }
          ]
        }
      ]
    }
  }
}
