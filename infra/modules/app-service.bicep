targetScope = 'resourceGroup'

resource stagingApp 'Microsoft.Web/sites@2023-12-01' existing = {
  name: 'cekide-api-staging'
}

resource productionApp 'Microsoft.Web/sites@2023-12-01' existing = {
  name: 'cekide-api'
}

output stagingName string = stagingApp.name
output stagingLocation string = stagingApp.location
output stagingState string = stagingApp.properties.state
output stagingIdentityPrincipalId string = stagingApp.identity.principalId
output stagingPlanId string = stagingApp.properties.serverFarmId

output productionName string = productionApp.name
output productionLocation string = productionApp.location
output productionState string = productionApp.properties.state
output productionIdentityPrincipalId string = productionApp.identity.principalId
output productionPlanId string = productionApp.properties.serverFarmId
