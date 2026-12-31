targetScope = 'resourceGroup'

@minLength(36)
@maxLength(36)
param developmentPrincipalId string

@minLength(36)
@maxLength(36)
param stagingPrincipalId string = '446b2b59-9468-4814-b273-a15a8b44bcbc'

@minLength(36)
@maxLength(36)
param productionPrincipalId string = 'a71db939-b848-448f-b0e1-f11adfb616d0'

param applyAccessPolicies bool = false

module appServices './modules/app-service.bicep' = {
  name: 'cekide-existing-app-services'
}

module keyVaultAccess './modules/key-vault.bicep' = if (applyAccessPolicies) {
  name: 'cekide-runtime-key-vault-access'
  params: {
    stagingPrincipalId: stagingPrincipalId
    productionPrincipalId: productionPrincipalId
  }
}

module blobAccess './modules/environment-access.bicep' = if (applyAccessPolicies) {
  name: 'cekide-blob-prefix-access'
  params: {
    developmentPrincipalId: developmentPrincipalId
    stagingPrincipalId: stagingPrincipalId
    productionPrincipalId: productionPrincipalId
  }
}

output resourceGroupName string = resourceGroup().name
output stagingAppService object = {
  name: appServices.outputs.stagingName
  location: appServices.outputs.stagingLocation
  state: appServices.outputs.stagingState
  runtimePrincipalId: appServices.outputs.stagingIdentityPrincipalId
  planId: appServices.outputs.stagingPlanId
}
output productionAppService object = {
  name: appServices.outputs.productionName
  location: appServices.outputs.productionLocation
  state: appServices.outputs.productionState
  runtimePrincipalId: appServices.outputs.productionIdentityPrincipalId
  planId: appServices.outputs.productionPlanId
}
output accessPoliciesApplied bool = applyAccessPolicies
