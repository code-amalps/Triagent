#Requires -Version 5.1
<#
.SYNOPSIS
    Exports routing, pricing and budgets from the admin API to a JSON file.

.DESCRIPTION
    Gateway keys are excluded: secrets are shown once and key hashes are installation-specific.
    Tenant IDs in budget entries must already exist (or be recreated) on the target installation.

.EXAMPLE
    $env:TOKENGATE_ADMIN_KEY = "tg_admin_..."
    ./scripts/config-export.ps1 -OutFile config/production.json
#>
param(
    [string]$BaseUrl = "http://localhost:8080",
    [string]$AdminKey = $env:TOKENGATE_ADMIN_KEY,
    [string]$OutFile
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($AdminKey)) {
    throw "Pass -AdminKey or set TOKENGATE_ADMIN_KEY."
}

if ([string]::IsNullOrWhiteSpace($OutFile)) {
    $OutFile = "tokengate-config-$(Get-Date -Format 'yyyyMMdd-HHmmss').json"
}

$headers = @{ Authorization = "Bearer $AdminKey" }
$bundle = Invoke-RestMethod -Uri "$($BaseUrl.TrimEnd('/'))/admin/v1/config/export" -Headers $headers -Method Get

$directory = Split-Path -Parent $OutFile
if (-not [string]::IsNullOrWhiteSpace($directory)) {
    New-Item -ItemType Directory -Force $directory | Out-Null
}

$bundle | ConvertTo-Json -Depth 50 | Set-Content -Path $OutFile -Encoding UTF8
Write-Host "Exported routing v$($bundle.routingVersion), $($bundle.pricing.Count) prices and $($bundle.budgets.Count) budgets to $OutFile"
