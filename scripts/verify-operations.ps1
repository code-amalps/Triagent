#Requires -Version 5.1
<#
.SYNOPSIS
    Executes the operations runbook locally against SQLite and records what happened.

.DESCRIPTION
    Starts the published API, seeds demo data, exercises the exact cache, exports and imports the
    portable config, takes an online backup, restarts on the restored database, and rotates a
    gateway key. It prints the observed values so the run can be recorded in docs/RUNBOOK.md.

    This is not a load test and not a production capacity claim. It is the P10c runbook rehearsal.

.PARAMETER Port
    Loopback port for the first API process.

.EXAMPLE
    ./scripts/verify-operations.ps1
#>
param(
    [int]$Port = 18090,
    [int]$RestoredPort = 18091,
    [string]$Configuration = "Debug",
    [switch]$Keep
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dll = Join-Path $root "src/TokenGate.Api/bin/$Configuration/net10.0/TokenGate.Api.dll"
$work = Join-Path ([IO.Path]::GetTempPath()) "tokengate-operations-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$database = Join-Path $work "tokengate.db"
$backup = Join-Path $work "tokengate-backup.db"
$bundleFile = Join-Path $work "config.json"
$log1 = Join-Path $work "api-1.log"
$log2 = Join-Path $work "api-2.log"
$tenantKey = "tg_live_dev_only_change_me"
$adminKey = "tg_admin_dev_only_change_me"
$processes = @()

if (-not (Test-Path $dll)) {
    Write-Host "Building the API in $Configuration ..."
    dotnet build (Join-Path $root "src/TokenGate.Api") --nologo -v q -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}

New-Item -ItemType Directory -Force $work | Out-Null
$env:Database__Provider = "Sqlite"
$env:Database__ConnectionString = "Data Source=$database"
$env:RateLimit__Enabled = "false"
$env:Cluster__ConfigSyncEnabled = "false"
$env:Providers__Mock__DefaultLatencyMs = "0"

function Start-Api([int]$listenPort, [string]$log, [string]$errorLog) {
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$listenPort"
    $env:ASPNETCORE_CONTENTROOT = Split-Path -Parent $dll
    $startArgs = @{
        FilePath = "dotnet"
        ArgumentList = "`"$dll`""
        PassThru = $true
        RedirectStandardOutput = $log
        RedirectStandardError = $errorLog
    }
    if ($env:OS -eq "Windows_NT") { $startArgs.WindowStyle = "Hidden" }
    $process = Start-Process @startArgs
    $script:processes += $process
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        try {
            $health = Invoke-RestMethod -Uri "http://127.0.0.1:$listenPort/healthz" -TimeoutSec 2
            if ($health.status -eq "ok") { return $process }
        }
        catch {
            Start-Sleep -Milliseconds 500
        }
    }

    throw "API did not become healthy on port $listenPort. See $log and $errorLog."
}

function Stop-Api($process) {
    if ($null -ne $process -and -not $process.HasExited) {
        $process.Kill()
        $process.WaitForExit(10000) | Out-Null
    }
}

function Invoke-Chat([string]$key, [string]$content) {
    $headers = @{ Authorization = "Bearer $key" }
    $body = @{
        model = "tg-cheap"
        messages = @(@{ role = "user"; content = $content })
        temperature = 0
    } | ConvertTo-Json -Depth 6
    return Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$Port/v1/chat/completions" `
        -Method Post -Headers $headers -ContentType "application/json" -Body $body
}

try {
    Write-Host "1/8 Starting the API with SQLite at $database ..."
    $api = Start-Api $Port $log1 (Join-Path $work "api-1.err")

    Write-Host "2/8 Seeding demo data and writing two requests ..."
    $adminHeaders = @{ Authorization = "Bearer $adminKey" }
    $seed = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/seed" -Method Post -Headers $adminHeaders
    "seed tenant=$($seed.tenantId) tenantKeyCreated=$($seed.tenantKeyCreated) pricesCreated=$($seed.pricesCreated)"

    $first = Invoke-Chat $tenantKey "operations runbook cache check"
    $second = Invoke-Chat $tenantKey "operations runbook cache check"
    "cache first=$($first.Headers['x-tg-cache']) second=$($second.Headers['x-tg-cache'])"
    if ($second.Headers["x-tg-cache"] -ne "HIT-EXACT") { throw "Expected HIT-EXACT on the second request." }

    Write-Host "3/8 Exporting the portable configuration ..."
    $bundle = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/config/export" -Headers $adminHeaders
    $bundle | ConvertTo-Json -Depth 50 | Set-Content -Path $bundleFile -Encoding UTF8
    "export format=$($bundle.format) routing=v$($bundle.routingVersion) prices=$($bundle.pricing.Count) budgets=$($bundle.budgets.Count)"

    Write-Host "4/8 Changing routing, then dry-running and applying the export ..."
    $routing = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/routing" -Headers $adminHeaders
    $config = $routing.config
    $config.aliases | Add-Member -NotePropertyName "tg-runbook-temp" -NotePropertyValue @{ chain = @("mock-small") } -Force
    $changed = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/routing?comment=runbook" -Method Put `
        -Headers $adminHeaders -ContentType "application/json" -Body ($config | ConvertTo-Json -Depth 20)
    "routing after change=v$($changed.version)"

    $dry = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/config/import?dryRun=true" -Method Post `
        -Headers $adminHeaders -ContentType "application/json" -Body (Get-Content $bundleFile -Raw)
    "import dry-run routingChanged=$($dry.routingChanged) pricesInserted=$($dry.pricing.inserted) budgetsInserted=$($dry.budgets.inserted)"

    $applied = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/config/import" -Method Post `
        -Headers $adminHeaders -ContentType "application/json" -Body (Get-Content $bundleFile -Raw)
    "import applied routing=v$($applied.routingVersion) routingChanged=$($applied.routingChanged) pricesInserted=$($applied.pricing.inserted) budgetsInserted=$($applied.budgets.inserted)"

    $after = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/routing" -Headers $adminHeaders
    if ($after.config.aliases.PSObject.Properties.Name -contains "tg-runbook-temp") {
        throw "The imported bundle did not restore the exported routing config."
    }

    Write-Host "5/8 Taking an online SQLite backup ..."
    dotnet $dll --backup $backup
    if ($LASTEXITCODE -ne 0) { throw "Backup failed." }
    "backup bytes=$((Get-Item $backup).Length)"

    Write-Host "6/8 Rotating a gateway key ..."
    $keyA = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/keys" -Method Post -Headers $adminHeaders `
        -ContentType "application/json" -Body (@{ role = "gateway"; defaultApp = "runbook" } | ConvertTo-Json)
    $keyB = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/keys" -Method Post -Headers $adminHeaders `
        -ContentType "application/json" -Body (@{ role = "gateway"; defaultApp = "runbook" } | ConvertTo-Json)
    $withA = Invoke-Chat $keyA.key "key rotation A"
    $withB = Invoke-Chat $keyB.key "key rotation B"
    Invoke-RestMethod -Uri "http://127.0.0.1:$Port/admin/v1/keys/$($keyA.id)" -Method Delete -Headers $adminHeaders | Out-Null
    $statusA = 0
    try {
        Invoke-Chat $keyA.key "key rotation A after revoke" | Out-Null
        $statusA = 200
    }
    catch {
        $statusA = [int]$_.Exception.Response.StatusCode
    }

    $withB2 = Invoke-Chat $keyB.key "key rotation B after revoke"
    "rotation A-before=$($withA.StatusCode) B-before=$($withB.StatusCode) A-after=$statusA B-after=$($withB2.StatusCode)"
    if ($statusA -ne 401) { throw "Revoked key A still worked." }

    Write-Host "7/8 Stopping the API and restoring the backup ..."
    Stop-Api $api
    dotnet $dll --restore $backup --yes
    if ($LASTEXITCODE -ne 0) { throw "Restore failed." }

    Write-Host "8/8 Starting on the restored database and checking usage ..."
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$RestoredPort"
    $api2 = Start-Api $RestoredPort $log2 (Join-Path $work "api-2.err")
    $summary = Invoke-RestMethod -Uri "http://127.0.0.1:$RestoredPort/admin/v1/usage/summary?from=2020-01-01&to=2030-01-01" `
        -Headers $adminHeaders
    "restored requests=$($summary.requests) promptTokens=$($summary.promptTokens) completionTokens=$($summary.completionTokens) costUsd=$($summary.costUsd)"
    if ($summary.requests -lt 1) { throw "The restored database lost the request rows." }

    $health = Invoke-RestMethod -Uri "http://127.0.0.1:$RestoredPort/admin/v1/system/health" -Headers $adminHeaders
    "health status=$($health.status) database=$($health.checks.database.status) meteringWritten=$($health.checks.metering.written) routing=v$($health.routing.version)"

    Write-Host ""
    Write-Host "Operations runbook rehearsal passed."
}
finally {
    foreach ($process in $processes) { Stop-Api $process }
    if (-not $Keep) {
        Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    }
    else {
        Write-Host "Artifacts kept in $work"
    }
}
