#Requires -Version 5.1
<#
.SYNOPSIS
    Seeds a compose deployment, sends 50 requests and asserts the dashboard totals.

.DESCRIPTION
    Used by .github/workflows/verify-docker.yml after `docker compose up -d --build`. It waits for
    the API, seeds the demo tenant, sends 50 non-streaming chat requests (ten prompts repeated
    five times so the exact cache is exercised), then polls the admin usage summary until the
    async writer has persisted them. It also fetches the dashboard root and records the observed
    numbers in a markdown artifact. It never sends provider traffic: compose uses the mock
    provider.

.PARAMETER BaseUrl
    Gateway base URL. Defaults to http://127.0.0.1:8080.

.PARAMETER UiUrl
    Dashboard URL. Defaults to http://127.0.0.1:8081/.

.PARAMETER ArtifactDirectory
    Directory for the markdown result. Defaults to artifacts/compose-smoke.
#>
param(
    [string]$BaseUrl = "http://127.0.0.1:8080",
    [string]$UiUrl = "http://127.0.0.1:8081/",
    [string]$ArtifactDirectory = "artifacts/compose-smoke"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$settingsPath = Join-Path $root "src/TokenGate.Api/appsettings.json"
$settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
$adminKey = $settings.Auth.DevAdminKey
$tenantKey = $settings.Auth.DevTenantKey
if ([string]::IsNullOrWhiteSpace($adminKey) -or [string]::IsNullOrWhiteSpace($tenantKey)) {
    throw "Development bootstrap keys are missing from appsettings.json."
}

$adminHeaders = @{ Authorization = "Bearer $adminKey" }
$tenantHeaders = @{
    Authorization = "Bearer $tenantKey"
    "x-tg-app" = "compose-smoke"
    "x-tg-feature" = "verification"
}

function Wait-Http([string]$Url, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    $last = "no response"
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $Url -TimeoutSec 3
            if ($response.StatusCode -ge 200 -and $response.StatusCode -lt 400) {
                return $response
            }
            $last = "HTTP $($response.StatusCode)"
        }
        catch {
            $last = $_.Exception.Message
        }

        Start-Sleep -Milliseconds 500
    }

    throw "Timed out waiting for $Url ($last)."
}

Write-Host "Waiting for the API at $BaseUrl ..."
Wait-Http "$BaseUrl/healthz" 120 | Out-Null
$ready = Wait-Http "$BaseUrl/readyz" 120
$readyJson = $ready.Content | ConvertFrom-Json
if ($readyJson.checks.cache -ne "Redis") {
    throw "Expected the compose cache provider to be Redis, found '$($readyJson.checks.cache)'."
}

Write-Host "Seeding the demo tenant ..."
$seed = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/seed" -Method Post -Headers $adminHeaders

Write-Host "Sending 50 requests ..."
$sent = 0
for ($i = 0; $i -lt 50; $i++) {
    $body = @{
        model = "tg-cheap"
        messages = @(@{ role = "user"; content = "compose smoke request $($i % 10)" })
        temperature = 0
        max_tokens = 32
    } | ConvertTo-Json -Depth 6

    $response = Invoke-WebRequest -UseBasicParsing -Uri "$BaseUrl/v1/chat/completions" `
        -Method Post -Headers $tenantHeaders -ContentType "application/json" -Body $body
    if ($response.StatusCode -ne 200) {
        throw "Request $i returned HTTP $($response.StatusCode)."
    }

    $sent++
}

Write-Host "Waiting for the async writer to persist $sent requests ..."
$deadline = (Get-Date).AddSeconds(60)
$summary = $null
while ((Get-Date) -lt $deadline) {
    $summary = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/usage/summary" -Headers $adminHeaders
    if ([long]$summary.requests -ge $sent) { break }
    Start-Sleep -Seconds 1
}

if ($null -eq $summary -or [long]$summary.requests -lt $sent) {
    throw "Expected at least $sent request rows, found $([long]$summary.requests)."
}

if ([long]$summary.promptTokens -le 0 -or [long]$summary.completionTokens -le 0) {
    throw "Dashboard totals have no token usage: prompt=$($summary.promptTokens), completion=$($summary.completionTokens)."
}

if ([long]$summary.cacheHits -le 0) {
    throw "Expected exact-cache hits from the repeated prompts, found $($summary.cacheHits)."
}

Write-Host "Checking the dashboard ..."
$ui = Wait-Http $UiUrl 60
if ($ui.Content -notmatch "<html") {
    throw "Dashboard root did not return an HTML document."
}

$recordedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
$markdown = @"
# Compose smoke result

- Recorded at (UTC): $recordedAt
- API: $BaseUrl
- Dashboard: $UiUrl
- Cache provider reported by `/readyz`: $($readyJson.checks.cache)
- Tenant: $($seed.tenantId)
- Requests sent: $sent
- Request rows observed: $($summary.requests)
- Prompt tokens: $($summary.promptTokens)
- Completion tokens: $($summary.completionTokens)
- Cache hits: $($summary.cacheHits)
- Cache hit ratio: $($summary.cacheHitRatio)
- Cost USD: $($summary.costUsd)
- Dashboard HTTP status: $($ui.StatusCode)
- Provider: mock (no external provider traffic)

Result: PASS
"@

New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null
$resultPath = Join-Path $ArtifactDirectory "compose-result.md"
Set-Content -LiteralPath $resultPath -Value $markdown -Encoding UTF8
Write-Host "Wrote $resultPath"
Write-Host "Compose smoke passed: $($summary.requests) requests, $($summary.cacheHits) cache hits."
