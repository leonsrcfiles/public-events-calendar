<#
.SYNOPSIS
  Puts the site on its custom domain (the domain is bought and its DNS kept at Cloudflare). Run once per
  environment, from the repository root, after the first deploy:
    ./infrastructure/scripts/bind-domain.ps1 -Environment prod -Domain leonsqueercalendar.com
  It tells you which DNS records to add at Cloudflare and waits until Azure has checked them and issued the
  free HTTPS certificate (this can take up to an hour).
#>
param(
    [string]$Environment = 'prod',
    [string]$AppName = 'lqc',
    [string]$Domain = 'leonsqueercalendar.com'
)
$ErrorActionPreference = 'Stop'

function Invoke-Az {
    $output = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args -join ' ') failed" }
    # One string, so ConvertFrom-Json also works in Windows PowerShell 5.1.
    return ($output -join "`n")
}

$rg = "rg-$AppName-$Environment"
$site = "swa-$AppName-$Environment"
$siteHost = Invoke-Az staticwebapp show --name $site --resource-group $rg --query defaultHostname --output tsv

# A bare domain (no www) is proven with a TXT record.
Invoke-Az staticwebapp hostname set --name $site --resource-group $rg --hostname $Domain `
    --validation-method dns-txt-token --no-wait --output none

$token = ''
for ($i = 0; $i -lt 30 -and -not $token; $i++) {
    Start-Sleep -Seconds 10
    $token = Invoke-Az staticwebapp hostname show --name $site --resource-group $rg --hostname $Domain `
        --query validationToken --output tsv
}
if (-not $token) { throw 'Azure did not give a validation token yet. Run this script again in a few minutes.' }

Write-Host @"

Add these records in Cloudflare (dash.cloudflare.com > $Domain > DNS > Records):

  Type   Name   Content                         Proxy status
  TXT    @      $token
  CNAME  @      $siteHost       DNS only (grey cloud)
  CNAME  www    $siteHost       Proxied (orange cloud)

Then, for www to redirect to ${Domain}: Rules > Redirect Rules > Create rule ("Redirect from WWW to root"
template), or: hostname equals www.$Domain -> dynamic redirect to concat("https://$Domain", http.request.uri.path), 301.

Keep the @ record "DNS only": Azure issues and renews the site's HTTPS certificate itself.
"@
Read-Host 'Press Enter once the records are saved'

Write-Host 'Waiting for Azure to check the domain and issue the certificate...'
for ($i = 0; $i -lt 120; $i++) {
    $status = Invoke-Az staticwebapp hostname show --name $site --resource-group $rg --hostname $Domain `
        --query status --output tsv
    if ($status -eq 'Ready') {
        Write-Host "https://$Domain is live."
        exit 0
    }
    if ($status -eq 'Failed') { throw "Azure couldn't validate $Domain. Check the TXT record and run this script again." }
    Start-Sleep -Seconds 30
}
Write-Host "Still '$status'. Check later in the Azure portal: $site > Custom domains."
