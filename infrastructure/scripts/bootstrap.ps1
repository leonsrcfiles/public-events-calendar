<#
.SYNOPSIS
  One-time setup of an environment: resource group + the identity GitHub Actions deploys as.
  Run from the repository root, signed in with `az login`:
    ./infrastructure/scripts/bootstrap.ps1 -Environment prod
  Then add the printed values to the GitHub environment (or let this script do it with the GitHub CLI).
#>
param(
    [string]$Environment = 'prod',
    [string]$Location = 'westus2'
)
$ErrorActionPreference = 'Stop'

function Invoke-Az {
    $output = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args -join ' ') failed" }
    # One string, so ConvertFrom-Json also works in Windows PowerShell 5.1.
    return ($output -join "`n")
}

$account = Invoke-Az account show --output json | ConvertFrom-Json
Write-Host "Subscription: $($account.name) ($($account.id))"

# Services this app uses; a new subscription may not have them turned on yet.
foreach ($ns in 'Microsoft.App', 'Microsoft.OperationalInsights', 'Microsoft.Sql', 'Microsoft.Storage', 'Microsoft.Web', 'Microsoft.ManagedIdentity', 'Microsoft.Consumption', 'Microsoft.Portal') {
    Invoke-Az provider register --namespace $ns --output none
}

$outputs = Invoke-Az deployment sub create `
    --name "bootstrap-$Environment" `
    --location $Location `
    --template-file infrastructure/bootstrap.bicep `
    --parameters "infrastructure/environments/$Environment.bootstrap.bicepparam" `
    --query properties.outputs --output json | ConvertFrom-Json

$vars = [ordered]@{
    AZURE_CLIENT_ID       = $outputs.AZURE_CLIENT_ID.value
    AZURE_TENANT_ID       = $outputs.AZURE_TENANT_ID.value
    AZURE_SUBSCRIPTION_ID = $outputs.AZURE_SUBSCRIPTION_ID.value
}

Write-Host "`nResource group $($outputs.resourceGroupName.value) is ready."
Write-Host "GitHub environment '$Environment' needs these variables:"
$vars.GetEnumerator() | ForEach-Object { Write-Host "  $($_.Key) = $($_.Value)" }

if (Get-Command gh -ErrorAction SilentlyContinue) {
    $answer = Read-Host "`nSet them now with the GitHub CLI (creates the '$Environment' environment)? [y/N]"
    if ($answer -eq 'y') {
        $repo = (& gh repo view --json nameWithOwner --jq .nameWithOwner)
        & gh api --method PUT "repos/$repo/environments/$Environment" --silent
        foreach ($v in $vars.GetEnumerator()) {
            & gh variable set $v.Key --env $Environment --body $v.Value
        }
        Write-Host "Done. Add the secrets next: gh secret set EMAIL_PASSWORD --env $Environment"
    }
}
