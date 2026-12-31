// Everything one environment of Leon's Queer Calendar runs on. Deployed into the environment's resource group
// (made by bootstrap.bicep) by .github/workflows/deploy.yml on every push to main:
//   az deployment group create -g rg-lqc-prod -f infrastructure/main.bicep -p infrastructure/environments/prod.bicepparam
//
//   Visitors ──► Static Web App (free)  ──► the React site
//            └─► Cloudflare R2 (useR2), or Blob Storage "public"  ──► data/*.json (calendar snapshot) + images/*
//   Admins   ──► Container App (API, scales to zero) ──► Azure SQL (free offer, pauses when idle)
//   On demand ─► Container Apps Job (same image, --run-bot; started by hand, no schedule)
//
// Targets $0/month: every piece is on a free plan or inside a monthly free allowance. A budget alert emails you
// if anything starts costing money.

@description('Short name used in every resource name.')
param appName string = 'lqc'

@description('Environment name, e.g. prod or staging.')
param environmentName string

param location string = resourceGroup().location

@description('Region for the Azure SQL server and database. Some regions stop accepting new SQL servers for a while (RegionDoesNotAllowProvisioning); then pick a nearby one.')
param sqlLocation string = location

@description('Static Web Apps (Free) is only offered in a few regions.')
@allowed(['westus2', 'centralus', 'eastus2', 'westeurope', 'eastasia'])
param staticWebAppLocation string = 'westus2'

@description('Custom domains for the site, e.g. ["leonsqueercalendar.com", "www.leonsqueercalendar.com"]. Bound to the Static Web App by scripts/bind-domain.ps1; listed here so the API and storage accept requests from them.')
param customDomains array = []

@description('Container image for the API and the bot job. The deploy workflow passes the image it just built.')
param apiImage string

@description('Registry login, only needed if the image is private (e.g. ghcr.io with a read:packages token).')
param registryServer string = 'ghcr.io'
param registryUsername string = ''
@secure()
param registryPassword string = ''

@description('Entra ID tenant and app registration (client) id of the admin sign-in (see docs/ADMIN_SETUP.md).')
param entraTenantId string
param entraClientId string

@description('Your Entra ID sign-in (e.g. you@outlook.com) and object id: you become the database admin and can upload to storage.')
param adminLogin string
param adminObjectId string

@description('Where budget alerts go.')
param alertEmail string

@description('Monthly budget in USD for this resource group; you get an email at 80% and when it is forecast to be exceeded.')
param monthlyBudget int = 5

@description('First day of the month the budget starts, yyyy-MM-01. Leave it alone after the first deploy.')
param budgetStartDate string

@description('Gmail account for the contact form (the app password is a secret).')
param emailUsername string
@secure()
param emailPassword string = ''

@description('Meta access token for reading Instagram posts (system user token). Optional: empty turns Instagram off.')
@secure()
param instagramAccessToken string = ''

@description('Keep the public files (images and calendar data) in Cloudflare R2, which has no charge for downloads, instead of Azure Blob Storage. Copy the files first: see "Public files on Cloudflare R2" in docs/DEPLOY.md.')
param useR2 bool = false
@description('Cloudflare account id (R2 > Overview). Not a secret.')
param r2AccountId string = ''
param r2Bucket string = ''
@description('The bucket\'s own domain, e.g. https://files.leonsqueercalendar.com')
param r2PublicUrl string = ''
@secure()
param r2AccessKeyId string = ''
@secure()
param r2SecretAccessKey string = ''

@description('Whether anyone may download the files in Azure Blob Storage. Turn off once the site runs on R2: downloads from Azure cost money past 100 GB a month.')
param azureFilesPublic bool = true

@description('Most vCores the database may use (serverless). The free offer covers 100,000 vCore-seconds a month.')
param sqlMaxVCores int = 1

var suffix = take(uniqueString(resourceGroup().id), 6)
var baseName = '${appName}-${environmentName}'
var tags = {
  app: appName
  environment: environmentName
}

// Built-in roles
var storageBlobDataContributor = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

// ---------------------------------------------------------------- Front end

resource site 'Microsoft.Web/staticSites@2023-12-01' = {
  name: 'swa-${baseName}'
  location: staticWebAppLocation
  tags: tags
  sku: {
    name: 'Free'
    tier: 'Free'
  }
  properties: {
    // Deployed by the workflow with the site's deployment token, not linked to the repo.
    stagingEnvironmentPolicy: 'Disabled'
    allowConfigFileUpdates: true
  }
}

var siteOrigins = concat(['https://${site.properties.defaultHostname}'], map(customDomains, d => 'https://${d}'))

// ---------------------------------------------------------------- Public files (snapshot + images)

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: toLower('st${appName}${environmentName}${suffix}')
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    accessTier: 'Hot'
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    // Anyone may READ the "public" container (it only holds what the public site shows), unless the site has moved to
    // R2 (azureFilesPublic = false). Writing needs Entra ID: account keys are turned off.
    allowBlobPublicAccess: azureFilesPublic
    allowSharedKeyAccess: false
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    cors: {
      corsRules: [
        {
          allowedOrigins: siteOrigins
          allowedMethods: ['GET', 'HEAD']
          allowedHeaders: ['*']
          exposedHeaders: ['ETag']
          maxAgeInSeconds: 3600
        }
      ]
    }
    // Deleted images can be recovered for a week.
    deleteRetentionPolicy: {
      enabled: true
      days: 7
    }
  }
}

resource publicContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'public'
  properties: {
    publicAccess: azureFilesPublic ? 'Blob' : 'None'
  }
}

var azureFilesUrl = '${storage.properties.primaryEndpoints.blob}${publicContainer.name}'
var publicFilesUrl = useR2 ? r2PublicUrl : azureFilesUrl

// ---------------------------------------------------------------- Identity the API and bot job run as

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${baseName}-api'
  location: location
  tags: tags
}

resource apiStorageRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, apiIdentity.id, storageBlobDataContributor)
  properties: {
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributor)
  }
}

// You can upload too (the one-time import of your local images).
resource adminStorageRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, adminObjectId, storageBlobDataContributor)
  properties: {
    principalId: adminObjectId
    principalType: 'User'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributor)
  }
}

// ---------------------------------------------------------------- Database

// The region is part of the name: a server name can't be reused in another region, even after a failed create.
resource sqlServer 'Microsoft.Sql/servers@2023-08-01' = {
  name: 'sql-${baseName}-${take(uniqueString(resourceGroup().id, sqlLocation), 6)}'
  location: sqlLocation
  tags: tags
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    // Entra ID sign-in only: no SQL passwords exist. You are the admin; the app's identity is added as a
    // database user by scripts/first-setup.ps1.
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      principalType: 'User'
      login: adminLogin
      sid: adminObjectId
      tenantId: tenant().tenantId
    }
  }
}

// Container Apps on the consumption plan have no fixed outbound address, so allow Azure services.
// (Only Entra ID identities that were given access can sign in.)
resource sqlAllowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sqlServer
  name: 'events'
  location: sqlLocation
  tags: tags
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: sqlMaxVCores
  }
  properties: {
    // Free offer: when the month's free allowance is used up, the database pauses until next month instead of billing.
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    // No autoPauseDelay: a free-offer database that auto-pauses only accepts Azure's default (it pauses after
    // 15 minutes without connections, fixed for free-offer databases).
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368 // 32 GB, the free size
    requestedBackupStorageRedundancy: 'Local'
    zoneRedundant: false
  }
}

var sqlConnectionString = 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Database=${database.name};Authentication=Active Directory Managed Identity;User Id=${apiIdentity.properties.clientId};Encrypt=True;Connect Timeout=60'

// ---------------------------------------------------------------- Container Apps (API + bot job)

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${baseName}'
  location: location
  tags: tags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    // The first 5 GB a month are free; cap ingestion far below that.
    workspaceCapping: {
      dailyQuotaGb: json('0.1')
    }
  }
}

resource containerEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${baseName}'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

var secrets = concat(
  empty(emailPassword) ? [] : [{ name: 'email-password', value: emailPassword }],
  empty(instagramAccessToken) ? [] : [{ name: 'instagram-access-token', value: instagramAccessToken }],
  empty(registryPassword) ? [] : [{ name: 'registry-password', value: registryPassword }],
  useR2
    ? [
        { name: 'r2-access-key-id', value: r2AccessKeyId }
        { name: 'r2-secret-access-key', value: r2SecretAccessKey }
      ]
    : []
)

var registries = empty(registryPassword)
  ? []
  : [
      {
        server: registryServer
        username: registryUsername
        passwordSecretRef: 'registry-password'
      }
    ]

var appSettings = concat(
  [
    { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
    { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
    { name: 'AZURE_CLIENT_ID', value: apiIdentity.properties.clientId }
    { name: 'Database__Provider', value: 'SqlServer' }
    { name: 'ConnectionStrings__Events', value: sqlConnectionString }
    { name: 'PublicStorage__ContainerUrl', value: azureFilesUrl }
    { name: 'AzureAd__TenantId', value: entraTenantId }
    { name: 'AzureAd__ClientId', value: entraClientId }
    { name: 'Email__Username', value: emailUsername }
    // No daily check: the bot runs only when an admin starts it.
    { name: 'EventBot__DailyEnabled', value: 'false' }
    { name: 'Cors__AllowedOrigins__0', value: 'https://${site.properties.defaultHostname}' }
  ],
  map(range(0, length(customDomains)), i => { name: 'Cors__AllowedOrigins__${i + 1}', value: 'https://${customDomains[i]}' }),
  empty(emailPassword) ? [] : [{ name: 'Email__Password', secretRef: 'email-password' }],
  empty(instagramAccessToken) ? [] : [{ name: 'EventBot__Instagram__AccessToken', secretRef: 'instagram-access-token' }],
  useR2
    ? [
        { name: 'PublicStorage__R2__AccountId', value: r2AccountId }
        { name: 'PublicStorage__R2__Bucket', value: r2Bucket }
        { name: 'PublicStorage__R2__PublicUrl', value: r2PublicUrl }
        { name: 'PublicStorage__R2__AccessKeyId', secretRef: 'r2-access-key-id' }
        { name: 'PublicStorage__R2__SecretAccessKey', secretRef: 'r2-secret-access-key' }
      ]
    : []
)

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'ca-${baseName}-api'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${apiIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: containerEnv.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      secrets: secrets
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: appSettings
        }
      ]
      // Scales to zero when idle (free), and never above one replica (the bot and rate limits live in memory).
      scale: {
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
  dependsOn: [
    apiStorageRole
  ]
}

resource botJob 'Microsoft.App/jobs@2024-03-01' = {
  name: 'caj-${baseName}-bot'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${apiIdentity.id}': {}
    }
  }
  properties: {
    environmentId: containerEnv.id
    configuration: {
      // On demand only (Leon checks every event anyway): the admin "Check now" button runs the bot in the API.
      // This job can still be started by hand: portal > the job > Run now, or `az containerapp job start`.
      triggerType: 'Manual'
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      replicaTimeout: 1800
      replicaRetryLimit: 0
      secrets: secrets
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'bot'
          image: apiImage
          args: ['--run-bot']
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: appSettings
        }
      ]
    }
  }
  dependsOn: [
    apiStorageRole
  ]
}

// ---------------------------------------------------------------- Cost guard

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'budget-${baseName}'
  properties: {
    category: 'Cost'
    amount: monthlyBudget
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStartDate
    }
    notifications: {
      actual80: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: [alertEmail]
      }
      forecast100: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [alertEmail]
      }
    }
  }
}

// ---------------------------------------------------------------- Portal dashboard

module dashboard 'modules/dashboard.bicep' = {
  name: 'dashboard'
  params: {
    name: 'dash-${baseName}'
    title: 'Leon\'s Queer Calendar – ${environmentName}'
    location: location
    tags: tags
    siteId: site.id
    siteHostname: site.properties.defaultHostname
    customDomains: customDomains
    storageId: storage.id
    publicDataUrl: publicFilesUrl
    databaseId: database.id
    apiId: api.id
    apiUrl: 'https://${api.properties.configuration.ingress.fqdn}'
    botJobId: botJob.id
    logsId: logs.id
    budgetName: budget.name
    monthlyBudget: monthlyBudget
  }
}

// ---------------------------------------------------------------- Outputs (read by the deploy workflow and scripts)

output staticWebAppName string = site.name
output siteHostname string = site.properties.defaultHostname
output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}'
output publicDataUrl string = publicFilesUrl
output azureFilesUrl string = azureFilesUrl
output storageAccountName string = storage.name
output sqlServerName string = sqlServer.name
output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output databaseName string = database.name
output apiIdentityName string = apiIdentity.name
output apiIdentityClientId string = apiIdentity.properties.clientId
output botJobName string = botJob.name
output entraTenantId string = entraTenantId
output entraClientId string = entraClientId
output dashboardUrl string = dashboard.outputs.url
