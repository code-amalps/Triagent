#Requires -Version 5.1
<#
.SYNOPSIS
Seeds the TokenGate demo tenant, gateway keys and effective-dated deployment prices.

.DESCRIPTION
Calls the admin seed endpoint. Run this after the API is listening and the database has
been migrated. The operation is idempotent: existing keys and prices are left untouched.

.PARAMETER BaseUrl
Base URL of the running gateway. Defaults to http://localhost:8080.

.PARAMETER AdminKey
Admin gateway key. Defaults to $env:TOKENGATE_ADMIN_KEY, then the development key from
src/TokenGate.Api/appsettings.json.
#>
param(
    [string]$BaseUrl = "http://localhost:8080",
    [string]$AdminKey = $env:TOKENGATE_ADMIN_KEY
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($AdminKey)) {
    $settingsPath = Join-Path $PSScriptRoot "..\src\TokenGate.Api\appsettings.json"
    if (Test-Path $settingsPath) {
        $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
        $AdminKey = $settings.Auth.DevAdminKey
    }
}

if ([string]::IsNullOrWhiteSpace($AdminKey)) {
    throw "No admin key supplied. Pass -AdminKey or set TOKENGATE_ADMIN_KEY."
}

$uri = $BaseUrl.TrimEnd("/") + "/admin/v1/seed"
$headers = @{ Authorization = "Bearer $AdminKey" }

Write-Host "Seeding TokenGate at $uri ..."
$result = Invoke-RestMethod -Uri $uri -Method Post -Headers $headers

Write-Host ("Tenant:        {0}" -f $result.tenantId)
Write-Host ("Team:          {0}" -f $result.teamId)
Write-Host ("Tenant key:    {0}" -f $(if ($result.tenantKeyCreated) { "created" } else { "already present" }))
Write-Host ("Admin key:     {0}" -f $(if ($result.adminKeyCreated) { "created" } else { "already present" }))
Write-Host ("Prices added:  {0}" -f $result.pricesCreated)
