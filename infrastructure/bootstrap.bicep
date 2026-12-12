// One-time setup for an environment, run by you (not by GitHub), once per environment:
//   az deployment sub create --location westus2 --template-file infrastructure/bootstrap.bicep \
//     --parameters infrastructure/environments/prod.bootstrap.bicepparam
// Creates the environment's resource group and the identity GitHub Actions signs in as (no secrets: GitHub's
// OIDC token is trusted for this repository's "<environment>" GitHub environment only).
targetScope = 'subscription'

@description('Short name used in every resource name.')
param appName string = 'lqc'

@description('Environment name, e.g. prod or staging. Also the GitHub environment name.')
param environmentName string

param location string = 'westus2'

@description('GitHub repository as it appears in GitHub\'s OIDC token subject: owner/name, or owner@ownerId/name@repoId for repositories that use immutable ids.')
param githubRepository string

var resourceGroupName = 'rg-${appName}-${environmentName}'

resource rg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: resourceGroupName
  location: location
  tags: {
    app: appName
    environment: environmentName
  }
}

module deployIdentity 'modules/deploy-identity.bicep' = {
  scope: rg
  name: 'deploy-identity'
  params: {
    name: 'id-${appName}-${environmentName}-deploy'
    location: location
    githubSubject: 'repo:${githubRepository}:environment:${environmentName}'
  }
}

output resourceGroupName string = rg.name
output AZURE_CLIENT_ID string = deployIdentity.outputs.clientId
output AZURE_TENANT_ID string = tenant().tenantId
output AZURE_SUBSCRIPTION_ID string = subscription().subscriptionId
