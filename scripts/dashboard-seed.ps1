#Requires -Version 5.1
<#
.SYNOPSIS
Seeds the demo tenant and generates Mock traffic so every dashboard page has data.

.DESCRIPTION
Calls the admin seed endpoint, creates demo budgets (idempotently), then sends a mix of
non-streaming and streaming chat completions through several models, apps and features.
Repeated prompts are sent with temperature 0 so the exact cache produces hits.

.PARAMETER BaseUrl
Gateway base URL. Defaults to http://localhost:8080.

.PARAMETER AdminKey
Admin gateway key. Defaults to $env:TOKENGATE_ADMIN_KEY then the dev key in appsettings.

.PARAMETER TenantKey
Tenant gateway key used for chat calls. Defaults to $env:TOKENGATE_TENANT_KEY then appsettings.

.PARAMETER Cycles
Number of traffic cycles. Each cycle sends 16 requests. Defaults to 5.
#>
param(
    [string]$BaseUrl = "http://localhost:8080",
    [string]$AdminKey = $env:TOKENGATE_ADMIN_KEY,
    [string]$TenantKey = $env:TOKENGATE_TENANT_KEY,
    [int]$Cycles = 5
)

$ErrorActionPreference = "Stop"
$BaseUrl = $BaseUrl.TrimEnd("/")

function Read-Setting([string]$path) {
    $settingsPath = Join-Path $PSScriptRoot "..\src\TokenGate.Api\appsettings.json"
    if (Test-Path $settingsPath) {
        return (Get-Content $settingsPath -Raw | ConvertFrom-Json)
    }
    return $null
}

$settings = Read-Setting
if ([string]::IsNullOrWhiteSpace($AdminKey) -and $settings) { $AdminKey = $settings.Auth.DevAdminKey }
if ([string]::IsNullOrWhiteSpace($TenantKey) -and $settings) { $TenantKey = $settings.Auth.DevTenantKey }

if ([string]::IsNullOrWhiteSpace($AdminKey)) { throw "No admin key. Pass -AdminKey or set TOKENGATE_ADMIN_KEY." }
if ([string]::IsNullOrWhiteSpace($TenantKey)) { throw "No tenant key. Pass -TenantKey or set TOKENGATE_TENANT_KEY." }

$adminHeaders = @{ Authorization = "Bearer $AdminKey" }

Write-Host "Seeding tenant, keys and prices at $BaseUrl ..."
$seed = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/seed" -Method Post -Headers $adminHeaders
Write-Host ("Tenant: {0}  Team: {1}  Prices added: {2}" -f $seed.tenantId, $seed.teamId, $seed.pricesCreated)

function Ensure-Budget($body) {
    $existing = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/budgets" -Method Get -Headers $adminHeaders
    $match = $existing.data | Where-Object {
        $_.app -eq $body.app -and $_.teamId -eq $body.teamId -and $_.hardLimit -eq $body.hardLimit
    }
    if (-not $match) {
        $payload = $body | ConvertTo-Json -Depth 5
        Invoke-RestMethod -Uri "$BaseUrl/admin/v1/budgets" -Method Post -Headers $adminHeaders `
            -ContentType "application/json" -Body $payload | Out-Null
        $label = if ($body.app) { $body.app } else { "tenant-wide" }
        Write-Host ("Created budget: {0}" -f $label)
    }
}

Write-Host "Ensuring demo budgets ..."
Ensure-Budget @{ tenantId = $seed.tenantId; monthlyUsd = 0.02; softPercent = 1; hardLimit = $false; app = $null; teamId = $null }
Ensure-Budget @{ tenantId = $seed.tenantId; monthlyUsd = 0.01; softPercent = 80; hardLimit = $true; app = "docs-search"; teamId = $null }

$apps = @(
    @{ name = "support-bot"; feature = "summarize" },
    @{ name = "docs-search"; feature = "classify" },
    @{ name = "sales-copilot"; feature = "extract" },
    @{ name = "code-review"; feature = "chat" }
)

$models = @("tg-cheap", "tg-premium", "tg-auto")
$prompts = @(
    "Summarize the customer complaint about a delayed invoice.",
    "Classify this ticket as billing, bug or feature request.",
    "Extract the order number and total from the message.",
    "Explain the retry policy in one paragraph.",
    "Draft a short reply apologizing for the outage.",
    "List three ways to reduce token spend on support chat.",
    "What does the cache hit ratio measure?",
    "Describe the fallback chain in TokenGate."
)

$sent = 0
$failures = 0
$repeatModel = "tg-cheap"
$repeatPrompt = $prompts[0]

for ($cycle = 0; $cycle -lt $Cycles; $cycle++) {
    for ($index = 0; $index -lt $apps.Count; $index++) {
        $app = $apps[$index]
        $model = $models[($cycle + $index) % $models.Count]
        $prompt = $prompts[($cycle * $apps.Count + $index) % $prompts.Count]
        $tags = if ($index % 2 -eq 0) { "extraction" } else { "reasoning" }
        $stream = ($index -eq 3)

        $body = @{
            model = $model
            messages = @(@{ role = "user"; content = $prompt })
            temperature = 0
            max_tokens = 64
        }
        if ($stream) { $body.stream = $true }

        $headers = @{
            Authorization = "Bearer $TenantKey"
            "x-tg-app" = $app.name
            "x-tg-feature" = $app.feature
            "x-tg-user" = "demo-user-$($index + 1)"
            "x-tg-tags" = $tags
        }

        try {
            if ($stream) {
                Invoke-WebRequest -Uri "$BaseUrl/v1/chat/completions" -Method Post -Headers $headers `
                    -ContentType "application/json" -Body ($body | ConvertTo-Json -Depth 6) `
                    -UseBasicParsing | Out-Null
            } else {
                Invoke-RestMethod -Uri "$BaseUrl/v1/chat/completions" -Method Post -Headers $headers `
                    -ContentType "application/json" -Body ($body | ConvertTo-Json -Depth 6) | Out-Null
            }
            $sent++
        } catch {
            $failures++
            Write-Warning ("Request failed: {0}" -f $_.Exception.Message)
        }
    }

    # Repeated identical prompt and model: first call misses, later cycles hit the exact cache.
    $repeatBody = @{
        model = $repeatModel
        messages = @(@{ role = "user"; content = $repeatPrompt })
        temperature = 0
        max_tokens = 64
    }
    $repeatHeaders = @{
        Authorization = "Bearer $TenantKey"
        "x-tg-app" = "support-bot"
        "x-tg-feature" = "summarize"
        "x-tg-user" = "demo-user-repeated"
    }

    try {
        Invoke-RestMethod -Uri "$BaseUrl/v1/chat/completions" -Method Post -Headers $repeatHeaders `
            -ContentType "application/json" -Body ($repeatBody | ConvertTo-Json -Depth 6) | Out-Null
        $sent++
    } catch {
        $failures++
        Write-Warning ("Repeat request failed: {0}" -f $_.Exception.Message)
    }
}

$budgets = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/budgets" -Method Get -Headers $adminHeaders
$alerts = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/alerts" -Method Get -Headers $adminHeaders

Write-Host ""
Write-Host ("Traffic: {0} requests sent, {1} failed." -f $sent, $failures)
Write-Host ("Budgets: {0}  Alerts: {1}" -f $budgets.data.Count, $alerts.data.Count)
Write-Host "Open the dashboard (npm start in web/tokengate-ui) and refresh each page."
