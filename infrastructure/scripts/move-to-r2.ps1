<#
.SYNOPSIS
  Copies the public files (images and calendar data) from Azure Blob Storage to Cloudflare R2, and checks that the
  bucket's domain serves them. From the repository root, signed in with `az login` as the admin named in the
  environment's .bicepparam file, after steps 1-3 of "Public files on Cloudflare R2" in docs/DEPLOY.md:
    ./infrastructure/scripts/move-to-r2.ps1 -Environment prod
  Safe to run again: it skips what's already there. Changes nothing on the live site. Needs the .NET 10 SDK.
#>
param(
    [string]$Environment = 'prod',
    [string]$AppName = 'lqc'
)
$ErrorActionPreference = 'Stop'

function Get-Param([string]$name) {
    $value = [regex]::Match($params, "(?m)^param $name = '([^']*)'").Groups[1].Value
    if (-not $value) { throw "Fill in $name in infrastructure/environments/$Environment.bicepparam first." }
    return $value
}

$params = Get-Content "infrastructure/environments/$Environment.bicepparam" -Raw
$accountId = Get-Param 'r2AccountId'
$bucket = Get-Param 'r2Bucket'
$publicUrl = (Get-Param 'r2PublicUrl').TrimEnd('/')
$domain = [regex]::Match($params, "param customDomains = \[\s*'([^']+)'").Groups[1].Value

$account = & az storage account list --resource-group "rg-$AppName-$Environment" --query '[0].primaryEndpoints.blob' --output tsv
if ($LASTEXITCODE -ne 0 -or -not $account) { throw "Couldn't find the storage account. Run az login first." }

$keyId = Read-Host 'R2 Access Key ID'
$secret = Read-Host 'R2 Secret Access Key (not shown)' -AsSecureString

$settings = @{
    ASPNETCORE_ENVIRONMENT                = 'Production'
    PublicStorage__ContainerUrl           = "$($account.Trim())public"
    PublicStorage__R2__AccountId          = $accountId
    PublicStorage__R2__Bucket             = $bucket
    PublicStorage__R2__PublicUrl          = $publicUrl
    PublicStorage__R2__AccessKeyId        = $keyId.Trim()
    PublicStorage__R2__SecretAccessKey    = (New-Object Net.NetworkCredential('', $secret)).Password.Trim()
    # Sign in to Azure Storage as your `az login` account (not another account signed in to Visual Studio).
    AZURE_TOKEN_CREDENTIALS               = 'AzureCliCredential'
}
try {
    foreach ($name in $settings.Keys) { Set-Item "Env:$name" $settings[$name] }
    & dotnet run --project backend/Events.Api --no-launch-profile -- copy-to-r2
    if ($LASTEXITCODE -ne 0) { throw 'Copying failed: see the message above. Nothing changed on the live site.' }
}
finally {
    foreach ($name in $settings.Keys) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
}

# What visitors' browsers will do: load the calendar data from the site's own address.
Write-Host "Checking $publicUrl/data/events.json ..."
try {
    $response = Invoke-WebRequest "$publicUrl/data/events.json" -Headers @{ Origin = "https://$domain" } -UseBasicParsing
}
catch {
    throw "The files are copied, but $publicUrl doesn't serve them yet: $($_.Exception.Message) Is the bucket's custom domain Active?"
}
if (-not $response.Headers['Access-Control-Allow-Origin']) {
    throw "The files are copied, but the bucket doesn't let https://$domain read them. Add the CORS policy from docs/DEPLOY.md, wait a minute, and run this again."
}

Write-Host "`nReady. $publicUrl serves the files and the site may read them."
Write-Host "Next: add the secrets R2_ACCESS_KEY_ID and R2_SECRET_ACCESS_KEY in GitHub (Settings > Environments > $Environment),"
Write-Host "then set useR2 = true in infrastructure/environments/$Environment.bicepparam and push."
