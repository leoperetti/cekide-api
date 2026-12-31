targetScope = 'resourceGroup'

param stagingPrincipalId string
param productionPrincipalId string

resource stagingVault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: 'cekide-key-vault-staging'
}

resource productionVault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: 'cekide-key-vault-prod'
}

var secretsUserRoleId = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '4633458b-17de-408a-b874-0445c86b69e6'
)

resource stagingSecretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(stagingVault.id, stagingPrincipalId, secretsUserRoleId)
  scope: stagingVault
  properties: {
    principalId: stagingPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: secretsUserRoleId
  }
}

resource productionSecretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(productionVault.id, productionPrincipalId, secretsUserRoleId)
  scope: productionVault
  properties: {
    principalId: productionPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: secretsUserRoleId
  }
}

output stagingVaultId string = stagingVault.id
output stagingRbacEnabled bool = stagingVault.properties.enableRbacAuthorization
output stagingSoftDeleteEnabled bool = stagingVault.properties.enableSoftDelete
output stagingPurgeProtectionEnabled bool = stagingVault.properties.enablePurgeProtection
output productionVaultId string = productionVault.id
output productionRbacEnabled bool = productionVault.properties.enableRbacAuthorization
output productionSoftDeleteEnabled bool = productionVault.properties.enableSoftDelete
output productionPurgeProtectionEnabled bool = productionVault.properties.enablePurgeProtection
