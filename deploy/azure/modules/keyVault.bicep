// Key Vault (RBAC mode) holding the application secrets, plus the user-assigned managed identity that the
// container apps and the migration job use to read them ("Key Vault Secrets User" on this vault only).
//
// The deploying identity writes secrets through the ARM control plane (Contributor is enough) but needs
// Microsoft.Authorization/roleAssignments/write for the role assignment below (Owner, User Access Administrator
// or Role Based Access Control Administrator on the resource group).

param location string
param tags object
param keyVaultName string
param identityName string

@description('Secrets to store: name -> value. Values come from @secure() parameters of main.bicep.')
@secure()
param secrets object

// Built-in role "Key Vault Secrets User" (read secret values).
var keyVaultSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: identityName
  location: location
  tags: tags
}

resource vault 'Microsoft.KeyVault/vaults@2025-05-01' = {
  name: keyVaultName
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7 // minimum; purge protection stays off so a demo can be fully torn down
    publicNetworkAccess: 'Enabled'
  }
}

resource vaultSecrets 'Microsoft.KeyVault/vaults/secrets@2025-05-01' = [
  for secret in items(secrets): {
    parent: vault
    name: secret.key
    properties: { value: secret.value }
  }
]

resource secretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, identity.id, keyVaultSecretsUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRoleId)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

output identityId string = identity.id
output vaultName string = vault.name
// Consumers reference this output, so they wait for the whole module - including the role assignment above.
// (RBAC propagation can still lag a few minutes on the very first deployment; a re-run fixes that.)
output vaultUri string = vault.properties.vaultUri
