// Generic single-container Container App (Consumption profile) used for api, worker, web, rabbitmq, redis, mailpit.

param name string
param location string
param tags object
param environmentId string
@description('Reads the Key Vault secrets. Empty for an app without secrets: it gets no identity at all.')
param identityId string = ''
param image string

@description('vCPU / memory must be a valid Consumption pair, e.g. 0.25/0.5Gi, 0.5/1Gi, 1/2Gi.')
param cpu string = '0.25'
param memory string = '0.5Gi'

@description('Plain environment variables and secret references: [{ name, value } | { name, secretRef }].')
param env array = []

@description('Key Vault-backed secrets: [{ name, keyVaultUrl }]. Resolved with the user-assigned identity.')
param keyVaultSecrets array = []

@description('Registry credentials ([] for public images).')
param registries array = []

@description('Ingress configuration, or null for no ingress (background worker).')
param ingress object?

param command array = []
param args array = []
param probes array = []
param minReplicas int = 0
param maxReplicas int = 1
param scaleRules array = []

resource app 'Microsoft.App/containerApps@2025-01-01' = {
  name: name
  location: location
  tags: tags
  identity: empty(identityId)
    ? { type: 'None' }
    : {
        type: 'UserAssigned'
        userAssignedIdentities: { '${identityId}': {} }
      }
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: ingress
      registries: registries
      secrets: [for secret in keyVaultSecrets: {
        name: secret.name
        keyVaultUrl: secret.keyVaultUrl
        identity: identityId
      }]
    }
    template: {
      containers: [
        {
          name: 'main'
          image: image
          command: empty(command) ? null : command
          args: empty(args) ? null : args
          env: env
          probes: probes
          resources: {
            cpu: json(cpu)
            memory: memory
          }
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        rules: scaleRules
      }
    }
  }
}

output name string = app.name
output fqdn string = ingress == null ? '' : app.properties.configuration.ingress.fqdn
