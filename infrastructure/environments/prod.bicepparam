// Production settings. To add another environment (e.g. staging), copy this file and
// prod.bootstrap.bicepparam with a new environmentName and domains; see docs/DEPLOY.md.
using '../main.bicep'

param environmentName = 'prod'
param location = 'westus2'
// West US 2 wasn't accepting new SQL servers (Dec 11, 2026); West US 3 (Phoenix) is the nearest alternative.
param sqlLocation = 'westus3'

// The site's domain (www redirects to it at Cloudflare; see docs/DEPLOY.md).
param customDomains = [
  'leonsqueercalendar.com'
]

// Admin sign-in app registration (docs/ADMIN_SETUP.md). Public identifiers, not secrets.
param entraTenantId = '1dace42f-07aa-4872-9b75-d509fa1ac212'
param entraClientId = 'c01b6abe-10a9-408e-bc56-d1e69f3f4a4f'

// You: `az ad signed-in-user show --query "{login: userPrincipalName, id: id}"`
param adminLogin = 'seattlequeercalendar_gmail.com#EXT#@seattlequeercalendargmail.onmicrosoft.com'
param adminObjectId = '9ff55812-9772-4542-bc79-6db87b5a82ef'

param alertEmail = 'seattlequeercalendar@gmail.com'
param budgetStartDate = '2026-12-01'

param emailUsername = 'seattlequeercalendar@gmail.com'

// Images and calendar data on Cloudflare R2 (docs/DEPLOY.md, "Public files on Cloudflare R2"). In this order:
//   1. fill in r2AccountId   2. run infrastructure/scripts/move-to-r2.ps1   3. useR2 = true and push
//   4. once the site works from R2: azureFilesPublic = false and push
param useR2 = true
param r2AccountId = '3b6766fc08d6c3a0609fbeb74ac44682'
param r2Bucket = 'lqc-prod-public'
param r2PublicUrl = 'https://files.leonsqueercalendar.com'
param azureFilesPublic = false
param r2AccessKeyId = readEnvironmentVariable('R2_ACCESS_KEY_ID', '')
param r2SecretAccessKey = readEnvironmentVariable('R2_SECRET_ACCESS_KEY', '')

// Set by the deploy workflow (from GitHub secrets / the image it built). Never put secrets in this file.
param apiImage = readEnvironmentVariable('API_IMAGE', 'mcr.microsoft.com/k8se/quickstart:latest')
param emailPassword = readEnvironmentVariable('EMAIL_PASSWORD', '')
param instagramAccessToken = readEnvironmentVariable('INSTAGRAM_ACCESS_TOKEN', '')
param registryUsername = readEnvironmentVariable('REGISTRY_USERNAME', '')
param registryPassword = readEnvironmentVariable('REGISTRY_PASSWORD', '')
