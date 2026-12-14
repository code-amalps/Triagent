<#
.SYNOPSIS
    Deploys the TokenGate demo topology to Azure.

.DESCRIPTION
    Creates or reuses a resource group and deploys deploy/azure/main.bicep:
    Container Apps (API + dashboard), Azure SQL serverless, Azure Cache for Redis, Key Vault,
    Log Analytics and Application Insights.

    Secrets are generated when not supplied through the environment:
      TOKENGATE_SQL_PASSWORD   SQL administrator password
      TOKENGATE_TENANT_KEY     bootstrap tenant gateway key
      TOKENGATE_ADMIN_KEY      bootstrap admin key
      TOKENGATE_USER_HASH      HMAC secret for user hashing
      OPENAI_API_KEY           optional OpenAI-compatible provider key

    This is a demo topology. See deploy/azure/README.md for the cost and security caveats.

.PARAMETER ResourceGroup
    Target resource group. Created when missing. Default tokengate-demo.

.PARAMETER Location
    Azure region. Default swedencentral.

.PARAMETER DryRun
    Validate the template and print the planned resource group without deploying.

.EXAMPLE
    ./deploy/azure/deploy.ps1 -DryRun

.EXAMPLE
    $env:TOKENGATE_SQL_PASSWORD = '...'; ./deploy/azure/deploy.ps1 -ResourceGroup tokengate-demo
#>
param(
    [string]$ResourceGroup = 'tokengate-demo',
    [string]$Location = 'swedencentral',
    [string]$NamePrefix = 'tokengate',
    [string]$ImageApi = 'ghcr.io/code-amalps/tokengate-api:latest',
    [string]$ImageUi = 'ghcr.io/code-amalps/tokengate-ui:latest',
    [string]$OpenAiBaseUrl = 'https://api.openai.com/v1',
    [string]$AlertEmail = '',
    [switch]$NoAlerts,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$template = Join-Path $PSScriptRoot 'main.bicep'
$outputFile = Join-Path $PSScriptRoot '.last-deployment.json'

function New-GatewayKey([string]$prefix) {
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $token = [Convert]::ToHexString($bytes).ToLowerInvariant()
    return "$prefix$token"
}

function Read-Secret([string]$name, [string]$environmentName) {
    $value = [Environment]::GetEnvironmentVariable($environmentName, 'Process')
    if (-not [string]::IsNullOrWhiteSpace($value)) {
        return $value
    }

    $secure = Read-Host "Enter $name" -AsSecureString
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    }
}

$az = Get-Command az -ErrorAction SilentlyContinue
$bicep = Get-Command bicep -ErrorAction SilentlyContinue
if (-not $az -and -not $bicep) {
    throw 'Azure CLI (az) or the Bicep CLI (bicep) is required. Install one from https://learn.microsoft.com/azure/azure-resource-manager/bicep/install.'
}

if ($az) {
    & az bicep build --file $template --stdout | Out-Null
}
else {
    & bicep build $template --stdout | Out-Null
}
if ($LASTEXITCODE -ne 0) {
    throw 'Bicep validation failed.'
}

if ($DryRun) {
    Write-Host "Bicep validated: $template"
    Write-Host "Would deploy to resource group '$ResourceGroup' in '$Location' using images:"
    Write-Host "  API: $ImageApi"
    Write-Host "  UI:  $ImageUi"
    Write-Host "  SLO alerts: $(if ($NoAlerts) { 'created but disabled' } else { 'enabled' }); email: $(if ([string]::IsNullOrWhiteSpace($AlertEmail)) { 'portal only' } else { $AlertEmail })"
    Write-Host 'No Azure calls were made. Run without -DryRun to deploy.'
    exit 0
}

if (-not $az) {
    throw 'Azure CLI (az) is required for deployment. Install it from https://learn.microsoft.com/cli/azure/install-azure-cli.'
}

& az account show --output none
if ($LASTEXITCODE -ne 0) {
    throw 'Not signed in. Run: az login'
}

$sqlPassword = Read-Secret 'the SQL administrator password' 'TOKENGATE_SQL_PASSWORD'
$tenantKey = [Environment]::GetEnvironmentVariable('TOKENGATE_TENANT_KEY', 'Process')
$adminKey = [Environment]::GetEnvironmentVariable('TOKENGATE_ADMIN_KEY', 'Process')
$userHash = [Environment]::GetEnvironmentVariable('TOKENGATE_USER_HASH', 'Process')
$openAiKey = [Environment]::GetEnvironmentVariable('OPENAI_API_KEY', 'Process')

if ([string]::IsNullOrWhiteSpace($tenantKey)) { $tenantKey = New-GatewayKey 'tg_live_' }
if ([string]::IsNullOrWhiteSpace($adminKey)) { $adminKey = New-GatewayKey 'tg_admin_' }
if ([string]::IsNullOrWhiteSpace($userHash)) { $userHash = New-GatewayKey 'h' }
if ($null -eq $openAiKey) { $openAiKey = '' }

Write-Host "Creating resource group $ResourceGroup in $Location ..."
& az group create --name $ResourceGroup --location $Location --output none
if ($LASTEXITCODE -ne 0) {
    throw 'Resource group creation failed.'
}

Write-Host 'Deploying the Bicep template. This takes several minutes ...'
$deploymentName = "tokengate-$(Get-Date -Format yyyyMMddHHmmss)"
$parameterFile = Join-Path $env:TEMP "tokengate-$([Guid]::NewGuid().ToString('N')).parameters.json"
$parameters = [ordered]@{
    '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
    contentVersion = '1.0.0.0'
    parameters = [ordered]@{
        namePrefix = @{ value = $NamePrefix }
        location = @{ value = $Location }
        imageApi = @{ value = $ImageApi }
        imageUi = @{ value = $ImageUi }
        openAiBaseUrl = @{ value = $OpenAiBaseUrl }
        sqlAdminPassword = @{ value = $sqlPassword }
        tenantKey = @{ value = $tenantKey }
        adminKey = @{ value = $adminKey }
        userHashSecret = @{ value = $userHash }
        openAiApiKey = @{ value = $openAiKey }
        alertEmail = @{ value = $AlertEmail }
        alertsEnabled = @{ value = -not $NoAlerts }
    }
}
try {
    $parameters | ConvertTo-Json -Depth 6 | Set-Content -Path $parameterFile -Encoding UTF8
    & az deployment group create `
        --resource-group $ResourceGroup `
        --name $deploymentName `
        --template-file $template `
        --parameters "@$parameterFile" `
        --output none
    if ($LASTEXITCODE -ne 0) {
        throw 'Deployment failed. Inspect the deployment in the Azure portal or with: az deployment group list -g <rg>.'
    }
}
finally {
    Remove-Item -Force $parameterFile -ErrorAction SilentlyContinue
}

$outputs = & az deployment group show `
    --resource-group $ResourceGroup `
    --name $deploymentName `
    --query 'properties.outputs' `
    -o json | ConvertFrom-Json

$record = [ordered]@{
    deployedAt = (Get-Date).ToUniversalTime().ToString('o')
    resourceGroup = $ResourceGroup
    apiUrl = $outputs.apiUrl.value
    dashboardUrl = $outputs.dashboardUrl.value
    tenantId = $outputs.tenantId.value
    tenantKey = $tenantKey
    adminKey = $adminKey
    sqlServer = $outputs.sqlServer.value
    redisHost = $outputs.redisHost.value
    keyVault = $outputs.keyVaultName.value
    applicationInsights = $outputs.applicationInsightsName.value
    actionGroup = $outputs.actionGroupName.value
}
$record | ConvertTo-Json -Depth 4 | Set-Content -Path $outputFile -Encoding UTF8

Write-Host ''
Write-Host "API:       $($record.apiUrl)"
Write-Host "Dashboard: $($record.dashboardUrl)"
Write-Host "Tenant id: $($record.tenantId)"
Write-Host ''
Write-Host "Bootstrap tenant key: $tenantKey"
Write-Host "Bootstrap admin key:  $adminKey"
Write-Host ''
Write-Host "Deployment details were written to $outputFile (gitignored, contains bootstrap keys)."
Write-Host "Tear down with: az group delete --name $ResourceGroup --yes --no-wait"
