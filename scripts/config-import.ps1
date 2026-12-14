#Requires -Version 5.1
<#
.SYNOPSIS
    Imports a configuration bundle exported by config-export.ps1.

.DESCRIPTION
    The import is additive and idempotent: routing is applied only when it differs from the newest
    persisted version, prices are inserted when no identical effective-dated price exists, and
    budgets are inserted when their tenant/team/app scope is new. Nothing is deleted.

    Always run with -DryRun first.

.EXAMPLE
    $env:TOKENGATE_ADMIN_KEY = "tg_admin_..."
    ./scripts/config-import.ps1 -InFile config/production.json -DryRun

.EXAMPLE
    ./scripts/config-import.ps1 -InFile config/production.json
#>
param(
    [string]$BaseUrl = "http://localhost:8080",
    [string]$AdminKey = $env:TOKENGATE_ADMIN_KEY,
    [Parameter(Mandatory = $true)]
    [string]$InFile,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($AdminKey)) {
    throw "Pass -AdminKey or set TOKENGATE_ADMIN_KEY."
}

if (-not (Test-Path $InFile)) {
    throw "Config bundle not found: $InFile"
}

$headers = @{
    Authorization = "Bearer $AdminKey"
    "Content-Type" = "application/json"
}

$body = Get-Content $InFile -Raw
$uri = "$($BaseUrl.TrimEnd('/'))/admin/v1/config/import"
if ($DryRun) {
    $uri = "$uri?dryRun=true"
}

$result = Invoke-RestMethod -Uri $uri -Headers $headers -Method Post -Body $body
$result | ConvertTo-Json -Depth 10
