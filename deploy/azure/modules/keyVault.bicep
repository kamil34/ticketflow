// Key Vault (RBAC mode) holding the application secrets. Who may read which one: appIdentity.bicep.
//
// The deploying identity writes secrets through the ARM control plane (Contributor is enough) but needs
// Microsoft.Authorization/roleAssignments/write for the role assignments in appIdentity.bicep (Owner, User Access
// Administrator or Role Based Access Control Administrator on the resource group).

param location string
param tags object
param keyVaultName string

@description('Secrets to store: name -> value. Values come from @secure() parameters of main.bicep.')
@secure()
param secrets object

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
