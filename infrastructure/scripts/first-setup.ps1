<#
.SYNOPSIS
  Run once per environment, after the first successful deploy from GitHub Actions. From the repository root,
  signed in with `az login` as the admin named in the environment's .bicepparam file:
    ./infrastructure/scripts/first-setup.ps1 -Environment prod

  1. Adds the site's addresses to the admin sign-in app registration (so signing in works on the live site).
  2. Lets the API's managed identity use the database.
  3. Copies your local calendar (events.db + uploaded images) into Azure. Skip with -SkipImport.
  Needs the .NET 10 SDK. Opens the database firewall to your current IP address while it runs.
#>
param(
    [string]$Environment = 'prod',
    [string]$AppName = 'lqc',
    [string]$SqlitePath = 'backend/Events.Api/events.db',
    [string]$ImagesFolder = 'backend/Events.Api/uploads',
    [switch]$SkipImport,
    # Skip step 1 (e.g. after adding the redirect addresses by hand in the Entra admin center).
    [switch]$SkipRedirects
)
$ErrorActionPreference = 'Stop'

function Invoke-Az {
    $output = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args -join ' ') failed" }
    # One string, so ConvertFrom-Json also works in Windows PowerShell 5.1.
    return ($output -join "`n")
}

$rg = "rg-$AppName-$Environment"
$o = Invoke-Az deployment group show --resource-group $rg --name main --query properties.outputs --output json | ConvertFrom-Json
$params = Get-Content "infrastructure/environments/$Environment.bicepparam" -Raw
$entraClientId = [regex]::Match($params, "param entraClientId = '([^']+)'").Groups[1].Value

# ---- 1. Sign-in redirect addresses (kept: the ones already there, e.g. localhost) ----
if (-not $SkipRedirects) {
    $domains = [regex]::Matches($params, "'([a-z0-9.-]+\.[a-z]{2,})'") | ForEach-Object { $_.Groups[1].Value } |
        Where-Object { $_ -notmatch 'quickstart|gmail' }
    $wanted = @("https://$($o.siteHostname.value)/redirect.html") + ($domains | ForEach-Object { "https://$_/redirect.html" })
    $app = Invoke-Az ad app show --id $entraClientId --output json | ConvertFrom-Json
    $uris = @($app.spa.redirectUris) + $wanted | Where-Object { $_ } | Select-Object -Unique
    $body = Join-Path ([IO.Path]::GetTempPath()) 'spa-redirects.json'
    # Written without a byte-order mark, which az can't read.
    [IO.File]::WriteAllText($body, (@{ spa = @{ redirectUris = @($uris) } } | ConvertTo-Json -Depth 3))
    # By object id: the applications(appId='...') form gets mangled on its way through az.cmd on Windows.
    Invoke-Az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$($app.id)" `
        --headers 'Content-Type=application/json' --body "@$body" --output none
    Remove-Item $body
    Write-Host "Sign-in redirect addresses: $($uris -join ', ')"
}

# ---- 2 & 3. Database access and import ----
$ip = (Invoke-RestMethod -Uri 'https://api.ipify.org').Trim()
Invoke-Az sql server firewall-rule create --resource-group $rg --server $o.sqlServerName.value `
    --name first-setup --start-ip-address $ip --end-ip-address $ip --output none
Write-Host "Database firewall open to $ip for this script."

$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:Database__Provider = 'SqlServer'
$env:ConnectionStrings__Events = "Server=tcp:$($o.sqlServerFqdn.value),1433;Database=$($o.databaseName.value);Authentication=Active Directory Default;Encrypt=True;Connect Timeout=60"
$env:PublicStorage__ContainerUrl = $o.publicDataUrl.value
$env:EventBot__DailyEnabled = 'false'
# Sign in to SQL and Storage as your `az login` account (not another account signed in to Visual Studio).
$env:AZURE_TOKEN_CREDENTIALS = 'AzureCliCredential'
try {
    # The database may be paused: the first connection waits up to a minute while it resumes.
    & dotnet run --project backend/Events.Api --no-launch-profile -- grant-db-access `
        --identity-name $o.apiIdentityName.value --client-id $o.apiIdentityClientId.value
    if ($LASTEXITCODE -ne 0) { throw 'grant-db-access failed' }

    if (-not $SkipImport) {
        # Full paths: dotnet run starts the app in the project's folder, not here.
        $sqliteFull = (Resolve-Path $SqlitePath).Path
        $imagesFull = (Resolve-Path $ImagesFolder).Path
        Write-Host "Importing $sqliteFull and $imagesFull (replaces everything in the Azure database)..."
        & dotnet run --project backend/Events.Api --no-launch-profile -- import-sqlite `
            --sqlite $sqliteFull --images-folder $imagesFull
        if ($LASTEXITCODE -ne 0) { throw 'import-sqlite failed' }
    }
}
finally {
    foreach ($name in 'ASPNETCORE_ENVIRONMENT', 'Database__Provider', 'ConnectionStrings__Events', 'PublicStorage__ContainerUrl', 'EventBot__DailyEnabled', 'AZURE_TOKEN_CREDENTIALS') {
        Remove-Item "Env:$name" -ErrorAction SilentlyContinue
    }
    Invoke-Az sql server firewall-rule delete --resource-group $rg --server $o.sqlServerName.value --name first-setup --output none
    Write-Host 'Database firewall rule removed.'
}

Write-Host "`nDone. Site: https://$($o.siteHostname.value)  API: $($o.apiUrl.value)"
Write-Host "Next: ./infrastructure/scripts/bind-domain.ps1 -Environment $Environment"
