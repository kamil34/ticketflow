// User-assigned managed identity of one app, with "Key Vault Secrets User" on exactly the secrets that app uses.
// The role is assigned per secret, not on the vault: code running inside one app can't read the secrets of another.

param location string
param tags object
param name string
param vaultName string

@description('Names of the Key Vault secrets this app may read.')
param secretNames array

// Built-in role "Key Vault Secrets User" (read secret values).
var keyVaultSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: name
  location: location
  tags: tags
}

resource vault 'Microsoft.KeyVault/vaults@2025-05-01' existing = {
  name: vaultName
}

resource vaultSecrets 'Microsoft.KeyVault/vaults/secrets@2025-05-01' existing = [
  for secretName in secretNames: {
    parent: vault
    name: secretName
  }
]

resource secretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for (secretName, i) in secretNames: {
    scope: vaultSecrets[i]
    name: guid(vaultSecrets[i].id, identity.id, keyVaultSecretsUserRoleId)
    properties: {
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRoleId)
      principalId: identity.properties.principalId
      principalType: 'ServicePrincipal'
    }
  }
]

// Apps reference this output, so they wait for the whole module - including the role assignments above.
// (RBAC propagation can still lag a few minutes on the very first deployment; a re-run fixes that.)
output identityId string = identity.id
