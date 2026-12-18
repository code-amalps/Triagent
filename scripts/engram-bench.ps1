#Requires -Version 5.1
<#
.SYNOPSIS
    Runs the P11 Engram joint-benchmark protocol scripts: validate, prepare, collect, report.

.DESCRIPTION
    Engram stays standalone and offline. TokenGate only observes each agent run through its
    request log. This script:
      validate  checks the 10-20 task task set (frozen repo commit, categories, prompts).
      prepare   finds or creates the `engram-bench` tenant and two gateway keys whose default apps
                are `engram-E0` and `engram-E1`; keys are written only to the gitignored
                artifacts/engram/credentials.json (prefixes are printed).
      collect   pulls /admin/v1/export/requests?format=csv for the benchmark tenant.
      report    attributes requests per condition/task/attempt, joins recorded outcomes and
                generates the markdown/CSV/JSON report with bootstrap confidence intervals.

    A real run needs provider credentials and an actual coding agent; it was not executed in the
    development environment. See bench/engram/README.md.

.PARAMETER Mode
    validate, prepare, collect or report.

.PARAMETER BaseUrl
    TokenGate base URL. Default http://localhost:8080.

.PARAMETER AdminKey
    Admin gateway key. Defaults to TOKENGATE_ADMIN_KEY (required for prepare and collect).

.PARAMETER Tasks
    Task set JSON path. Default bench/engram/tasks/tasks.example.json.

.PARAMETER OutDirectory
    Directory for the collected requests export. Default artifacts/engram/run.

.PARAMETER CredentialsPath
    Local gitignored file for the generated E0/E1 gateway keys.

.PARAMETER Outcomes
    Outcome CSV path for report mode. Defaults to <OutDirectory>/outcomes.csv.

.PARAMETER OutputDirectory
    Report output directory for report mode.

.PARAMETER Label
    Run label recorded in the report (agent/model/provider); never put secrets here.

.PARAMETER From
    Optional ISO-8601 lower bound for the request export.

.PARAMETER To
    Optional ISO-8601 upper bound for the request export.

.PARAMETER TenantId
    Optional benchmark tenant id; otherwise read from the credentials file.

.PARAMETER Mock
    Marks the report as a mock/scaffold run (never evidence of Engram's effect).

.PARAMETER Reset
    Creates fresh E0/E1 keys even if a credentials file already exists.

.EXAMPLE
    ./scripts/engram-bench.ps1 -Mode validate

.EXAMPLE
    ./scripts/engram-bench.ps1 -Mode report -Label 'mock scaffold' -Mock
#>
param(
    [ValidateSet('validate', 'prepare', 'collect', 'report')]
    [string]$Mode = 'validate',
    [string]$BaseUrl = 'http://localhost:8080',
    [string]$AdminKey = $env:TOKENGATE_ADMIN_KEY,
    [string]$Tasks = 'bench/engram/tasks/tasks.example.json',
    [string]$OutDirectory = 'artifacts/engram/run',
    [string]$CredentialsPath = 'artifacts/engram/credentials.json',
    [string]$Outcomes = '',
    [string]$OutputDirectory = 'docs/benchmark/engram',
    [string]$Label = 'unspecified',
    [string]$From = '',
    [string]$To = '',
    [string]$TenantId = '',
    [switch]$Mock,
    [switch]$Reset
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $BaseUrl = $BaseUrl.TrimEnd('/')

    function Invoke-BenchmarkCli {
        param([string[]]$Arguments)
        & dotnet run --project src/TokenGate.Benchmark -c Release -- @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "TokenGate.Benchmark exited with code $LASTEXITCODE."
        }
    }

    function Assert-AdminKey {
        if ([string]::IsNullOrWhiteSpace($AdminKey)) {
            throw 'Admin key required. Set TOKENGATE_ADMIN_KEY or pass -AdminKey.'
        }
    }

    function Read-Credentials {
        if (-not (Test-Path -LiteralPath $CredentialsPath)) {
            return $null
        }
        return Get-Content -LiteralPath $CredentialsPath -Raw | ConvertFrom-Json
    }

    if ($Mode -eq 'validate') {
        Invoke-BenchmarkCli @('engram', 'validate', '--tasks', $Tasks)
        return
    }

    if ($Mode -eq 'prepare') {
        Assert-AdminKey
        $adminHeaders = @{ Authorization = "Bearer $AdminKey" }
        $tenants = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/tenants" -Headers $adminHeaders
        $tenant = @($tenants.data | Where-Object { $_.name -eq 'engram-bench' }) | Select-Object -First 1
        if ($null -eq $tenant) {
            Write-Host 'Creating tenant engram-bench ...'
            $created = Invoke-RestMethod -Uri "$BaseUrl/admin/v1/tenants" -Method Post `
                -Headers $adminHeaders -ContentType 'application/json' `
                -Body (@{ name = 'engram-bench'; teamName = 'engram-bench' } | ConvertTo-Json)
            $tenant = $created
        }

        $tenantIdValue = [string]$tenant.id
        $credentials = Read-Credentials
        if ($null -ne $credentials -and -not $Reset -and [string]$credentials.tenantId -eq $tenantIdValue) {
            Write-Host "Reusing existing E0/E1 keys for tenant $tenantIdValue from $CredentialsPath."
            Write-Host ("E0 key prefix: {0}" -f $credentials.keyPrefixE0)
            Write-Host ("E1 key prefix: {0}" -f $credentials.keyPrefixE1)
            return
        }

        function New-ConditionKey([string]$defaultApp) {
            $body = @{
                tenantId = $tenantIdValue
                defaultApp = $defaultApp
                role = 'gateway'
            } | ConvertTo-Json
            return Invoke-RestMethod -Uri "$BaseUrl/admin/v1/keys" -Method Post `
                -Headers $adminHeaders -ContentType 'application/json' -Body $body
        }

        $e0 = New-ConditionKey 'engram-E0'
        $e1 = New-ConditionKey 'engram-E1'
        $directory = Split-Path -Parent $CredentialsPath
        if (-not [string]::IsNullOrWhiteSpace($directory)) {
            New-Item -ItemType Directory -Force -Path $directory | Out-Null
        }

        $record = [ordered]@{
            tenantId = $tenantIdValue
            tenantName = 'engram-bench'
            baseUrl = $BaseUrl
            keyE0 = [string]$e0.key
            keyE1 = [string]$e1.key
            keyIdE0 = [string]$e0.id
            keyIdE1 = [string]$e1.id
            keyPrefixE0 = [string]$e0.keyPrefix
            keyPrefixE1 = [string]$e1.keyPrefix
            createdAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        }
        $json = $record | ConvertTo-Json
        $credentialsFullPath = if ([IO.Path]::IsPathRooted($CredentialsPath)) {
            $CredentialsPath
        }
        else {
            Join-Path (Get-Location).Path $CredentialsPath
        }
        [IO.File]::WriteAllText(
            $credentialsFullPath,
            $json,
            (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "Tenant id: $tenantIdValue"
        Write-Host ("E0 key prefix: {0}" -f $e0.keyPrefix)
        Write-Host ("E1 key prefix: {0}" -f $e1.keyPrefix)
        Write-Host "Keys written to gitignored $CredentialsPath (never commit this file)."
        return
    }

    if ($Mode -eq 'collect') {
        Assert-AdminKey
        $credentials = Read-Credentials
        $tenantIdValue = if (-not [string]::IsNullOrWhiteSpace($TenantId)) {
            $TenantId
        }
        elseif ($null -ne $credentials) {
            [string]$credentials.tenantId
        }
        else {
            ''
        }

        if ([string]::IsNullOrWhiteSpace($tenantIdValue)) {
            throw 'Tenant id required. Pass -TenantId or run -Mode prepare first.'
        }

        New-Item -ItemType Directory -Force -Path $OutDirectory | Out-Null
        $query = "format=csv&tenant=$([uri]::EscapeDataString($tenantIdValue))&limit=10000"
        if (-not [string]::IsNullOrWhiteSpace($From)) {
            $query += "&from=$([uri]::EscapeDataString($From))"
        }
        if (-not [string]::IsNullOrWhiteSpace($To)) {
            $query += "&to=$([uri]::EscapeDataString($To))"
        }

        $uri = "$BaseUrl/admin/v1/export/requests?$query"
        $response = Invoke-WebRequest -UseBasicParsing -Uri $uri -Headers @{ Authorization = "Bearer $AdminKey" }
        $target = Join-Path $OutDirectory 'requests.csv'
        $targetFullPath = if ([IO.Path]::IsPathRooted($target)) {
            $target
        }
        else {
            Join-Path (Get-Location).Path $target
        }
        [IO.File]::WriteAllText(
            $targetFullPath,
            $response.Content,
            (New-Object System.Text.UTF8Encoding($false)))
        $lines = @($response.Content -split "`n" | Where-Object { $_.Trim().Length -gt 0 }).Count
        Write-Host "Wrote $target ($([Math]::Max(0, $lines - 1)) request rows)."
        return
    }

    if ($Mode -eq 'report') {
        $requests = Join-Path $OutDirectory 'requests.csv'
        if (-not (Test-Path -LiteralPath $requests)) {
            throw "Request export '$requests' not found. Run -Mode collect first or pass -OutDirectory."
        }
        if ([string]::IsNullOrWhiteSpace($Outcomes)) {
            $Outcomes = Join-Path $OutDirectory 'outcomes.csv'
        }
        if (-not (Test-Path -LiteralPath $Outcomes)) {
            throw "Outcome CSV '$Outcomes' not found. Record success, wall time and condition per task/attempt first."
        }

        $arguments = @(
            'engram', 'report',
            '--tasks', $Tasks,
            '--requests', $requests,
            '--outcomes', $Outcomes,
            '--output-dir', $OutputDirectory,
            '--label', $Label
        )
        if ($Mock) { $arguments += '--mock' }
        Invoke-BenchmarkCli $arguments
        Write-Host "Report: $(Join-Path $OutputDirectory 'report.md')"
        return
    }
}
finally {
    Pop-Location
}
