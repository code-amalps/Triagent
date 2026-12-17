#Requires -Version 5.1
<#
.SYNOPSIS
    Runs the local verification gate and records PASS/SKIP/FAIL for each check.

.DESCRIPTION
    Runs the repository checks that can be executed on a developer machine:
      - dotnet build (Release), full test suite, dotnet format --verify-no-changes
      - link check (offline or -Online), mkdocs build --strict when installed
      - dashboard tests and production build when node_modules is present
      - Docker API and dashboard image builds plus container smoke checks
      - Redis Stack HNSW live test through Testcontainers (requires Docker)
      - two-replica kind smoke test via deploy/kind/smoke.ps1 (requires docker, kind,
        kubectl and helm)

    Missing prerequisites produce an explicit SKIP with the reason; a failing check produces
    FAIL and the script exits 1. Docker/kind checks are never faked. Results are written to
    docs/operations/2026-12-17-verification.md manually from the observed run.

.PARAMETER OfflineLinks
    Skip the -Online URL check in scripts/ci/check-links.ps1.

.PARAMETER SkipDocker
    Skip the Docker image build/run smoke and the Redis Stack live test.

.PARAMETER SkipKind
    Skip the two-replica kind smoke test.

.EXAMPLE
    ./scripts/verify-local.ps1

.EXAMPLE
    ./scripts/verify-local.ps1 -OfflineLinks -SkipKind
#>
param(
    [switch]$OfflineLinks,
    [switch]$SkipDocker,
    [switch]$SkipKind
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$results = New-Object System.Collections.Generic.List[object]

function Add-Result {
    param([string]$Name, [string]$Status, [string]$Detail)

    $item = New-Object psobject -Property @{
        Name = $Name
        Status = $Status
        Detail = $Detail
    }
    $results.Add($item) | Out-Null
    Write-Host ("[{0}] {1}: {2}" -f $Status, $Name, $Detail)
}

function Invoke-Checked {
    param([string]$FilePath, [string[]]$Arguments, [string]$Label)

    # Windows PowerShell 5.1 turns native stderr into a terminating error when
    # $ErrorActionPreference is Stop, so relax it locally and rely on the exit code.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $FilePath @Arguments 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) {
        $tail = ($output | Select-Object -Last 30) -join [Environment]::NewLine
        throw "$Label exited with code $code.`n$tail"
    }

    return $output
}

function Invoke-Step {
    param([string]$Name, [scriptblock]$Action)

    try {
        $detail = & $Action
        if ($null -eq $detail) { $detail = 'ok' }
        Add-Result -Name $Name -Status 'PASS' -Detail ([string]$detail).Trim()
    }
    catch {
        Add-Result -Name $Name -Status 'FAIL' -Detail $_.Exception.Message
    }
}

function Test-CommandAvailable {
    param([string]$Name)

    return $null -ne (Get-Command $Name -ErrorAction SilentlyContinue)
}

function Get-DockerInfo {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & docker info 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    return @{ Code = $code; Output = $output }
}

function Test-DockerAvailable {
    if (-not (Test-CommandAvailable 'docker')) {
        return $false
    }

    return ((Get-DockerInfo).Code -eq 0)
}

function Get-DockerUnavailableReason {
    if (-not (Test-CommandAvailable 'docker')) {
        return 'docker CLI is not on PATH.'
    }

    $info = Get-DockerInfo
    if ($info.Code -eq 0) { return '' }
    $first = (($info.Output -split "`r?`n") | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -First 1)
    if ($null -eq $first) { $first = 'Docker daemon did not respond.' }
    return "Docker daemon is unavailable: $($first.Trim())"
}

function Get-FreePort {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try {
        return ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    }
    finally {
        $listener.Stop()
    }
}

function Wait-Url {
    param([string]$Url, [int]$Seconds)

    $deadline = (Get-Date).AddSeconds($Seconds)
    $lastError = 'no response'
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $Url -TimeoutSec 3
            if ($response.StatusCode -ge 200 -and $response.StatusCode -lt 400) {
                return $response
            }
            $lastError = "HTTP $($response.StatusCode)"
        }
        catch {
            $lastError = $_.Exception.Message
        }

        Start-Sleep -Milliseconds 500
    }

    throw "Timed out waiting for $Url ($lastError)."
}

Push-Location $root
try {
    $dockerAvailable = Test-DockerAvailable
    $dockerReason = if ($dockerAvailable) { '' } else { Get-DockerUnavailableReason }

    Invoke-Step -Name 'dotnet build (Release)' -Action {
        $output = Invoke-Checked -FilePath 'dotnet' -Arguments @('build', 'TokenGate.sln', '-c', 'Release', '--nologo') -Label 'dotnet build'
        $summary = ($output | Where-Object { $_ -match 'Build succeeded|Warning\(s\)|Error\(s\)' } | Select-Object -Last 3) -join '; '
        if ([string]::IsNullOrWhiteSpace($summary)) { 'build succeeded' } else { $summary }
    }

    Invoke-Step -Name 'dotnet test (Release)' -Action {
        $output = Invoke-Checked -FilePath 'dotnet' -Arguments @('test', 'TokenGate.sln', '-c', 'Release', '--no-build', '--nologo') -Label 'dotnet test'
        $lines = @($output | Where-Object { $_ -match 'Passed!|Failed!|Skipped!' })
        if ($lines.Count -eq 0) { 'tests passed' } else { ($lines -join '; ') }
    }

    Invoke-Step -Name 'dotnet format --verify-no-changes' -Action {
        Invoke-Checked -FilePath 'dotnet' -Arguments @('format', 'TokenGate.sln', '--verify-no-changes', '--no-restore') -Label 'dotnet format' | Out-Null
        'no formatting changes'
    }

    Invoke-Step -Name 'link check' -Action {
        $linkScript = Join-Path $root 'scripts/ci/check-links.ps1'
        $linkArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $linkScript)
        if (-not $OfflineLinks) { $linkArgs += '-Online' }
        $output = Invoke-Checked -FilePath 'powershell' -Arguments $linkArgs -Label 'link check'
        ($output | Where-Object { $_ -match 'Link check passed' } | Select-Object -Last 1)
    }

    if (Test-CommandAvailable 'mkdocs') {
        Invoke-Step -Name 'mkdocs build --strict' -Action {
            $output = Invoke-Checked -FilePath 'mkdocs' -Arguments @('build', '--strict') -Label 'mkdocs build'
            ($output | Where-Object { $_ -match 'Documentation built' } | Select-Object -Last 1)
        }
    }
    else {
        Add-Result -Name 'mkdocs build --strict' -Status 'SKIP' -Detail 'mkdocs is not installed.'
    }

    $uiRoot = Join-Path $root 'web/tokengate-ui'
    if ((Test-CommandAvailable 'npm') -and (Test-Path -LiteralPath (Join-Path $uiRoot 'node_modules'))) {
        Invoke-Step -Name 'dashboard tests' -Action {
            Push-Location $uiRoot
            try {
                $output = Invoke-Checked -FilePath 'npm' -Arguments @('test', '--', '--watch=false') -Label 'dashboard tests'
                $plain = [regex]::Replace(($output | Out-String), '\x1B\[[0-9;?]*[ -/]*[@-~]', '')
                $match = [regex]::Match($plain, 'Tests\s+(\d+)\s+passed')
                if ($match.Success) { "Angular tests passed: $($match.Groups[1].Value)" } else { 'Angular test suite passed' }
            }
            finally {
                Pop-Location
            }
        }

        Invoke-Step -Name 'dashboard build' -Action {
            Push-Location $uiRoot
            try {
                Invoke-Checked -FilePath 'npm' -Arguments @('run', 'build') -Label 'dashboard build' | Out-Null
                'production bundle built'
            }
            finally {
                Pop-Location
            }
        }
    }
    else {
        Add-Result -Name 'dashboard tests and build' -Status 'SKIP' -Detail 'npm or web/tokengate-ui/node_modules is missing; run npm ci in web/tokengate-ui.'
    }

    if ($SkipDocker) {
        Add-Result -Name 'Docker build/run smoke' -Status 'SKIP' -Detail 'skipped by -SkipDocker.'
        Add-Result -Name 'Redis Stack HNSW live test' -Status 'SKIP' -Detail 'skipped by -SkipDocker.'
    }
    elseif (-not $dockerAvailable) {
        Add-Result -Name 'Docker build/run smoke' -Status 'SKIP' -Detail $dockerReason
        Add-Result -Name 'Redis Stack HNSW live test' -Status 'SKIP' -Detail $dockerReason
    }
    else {
        Invoke-Step -Name 'Docker build/run smoke' -Action {
            Invoke-Checked -FilePath 'docker' -Arguments @('build', '-f', 'src/TokenGate.Api/Dockerfile', '-t', 'tokengate-api:verify', '.') -Label 'API image build' | Out-Null
            Invoke-Checked -FilePath 'docker' -Arguments @('build', '-t', 'tokengate-ui:verify', 'web/tokengate-ui') -Label 'dashboard image build' | Out-Null

            $apiPort = Get-FreePort
            $uiPort = Get-FreePort
            $apiContainer = "tokengate-verify-api-$PID"
            $uiContainer = "tokengate-verify-ui-$PID"
            $apiName = $null
            $uiName = $null
            try {
                $apiName = (Invoke-Checked -FilePath 'docker' -Arguments @(
                    'run', '-d', '--rm', '--name', $apiContainer,
                    '-p', "${apiPort}:8080",
                    '-e', 'Database__ConnectionString=Data Source=/data/verify.db',
                    'tokengate-api:verify'
                ) -Label 'API container start' | Select-Object -Last 1).Trim()
                $health = Wait-Url -Url "http://127.0.0.1:$apiPort/healthz" -Seconds 90
                $healthJson = $health.Content | ConvertFrom-Json
                if ([string]::IsNullOrWhiteSpace($healthJson.version)) {
                    throw 'API /healthz did not report a version.'
                }

                $uiName = (Invoke-Checked -FilePath 'docker' -Arguments @(
                    'run', '-d', '--rm', '--name', $uiContainer,
                    '-p', "${uiPort}:8080",
                    '-e', "API_HOST=127.0.0.1:$apiPort",
                    'tokengate-ui:verify'
                ) -Label 'dashboard container start' | Select-Object -Last 1).Trim()
                $ui = Wait-Url -Url "http://127.0.0.1:$uiPort/" -Seconds 60
                if ($ui.Content -notmatch '<html') {
                    throw 'Dashboard container did not return an HTML document.'
                }

                "API and dashboard images built and ran; /healthz version $($healthJson.version), dashboard HTTP 200"
            }
            finally {
                foreach ($name in @($apiName, $uiName)) {
                    if (-not [string]::IsNullOrWhiteSpace($name)) {
                        $previous = $ErrorActionPreference
                        $ErrorActionPreference = 'Continue'
                        try { & docker rm -f $name 2>&1 | Out-Null } finally { $ErrorActionPreference = $previous }
                    }
                }
            }
        }

        Invoke-Step -Name 'Redis Stack HNSW live test' -Action {
            $previous = $env:TOKENGATE_REDIS_STACK_TEST
            $env:TOKENGATE_REDIS_STACK_TEST = '1'
            try {
                $output = Invoke-Checked -FilePath 'dotnet' -Arguments @(
                    'test', 'tests/TokenGate.Cache.Tests/TokenGate.Cache.Tests.csproj',
                    '-c', 'Release', '--no-build', '--nologo',
                    '--filter', 'FullyQualifiedName~RedisSemanticIndexLiveTests'
                ) -Label 'Redis Stack live test'
                $line = $output | Where-Object { $_ -match 'Passed!|Failed!' } | Select-Object -Last 1
                if ($null -eq $line) { 'Redis Stack live test passed' } else { $line.Trim() }
            }
            finally {
                if ($null -eq $previous) {
                    Remove-Item Env:\TOKENGATE_REDIS_STACK_TEST -ErrorAction SilentlyContinue
                }
                else {
                    $env:TOKENGATE_REDIS_STACK_TEST = $previous
                }
            }
        }
    }

    if ($SkipKind) {
        Add-Result -Name 'kind 2-replica smoke' -Status 'SKIP' -Detail 'skipped by -SkipKind.'
    }
    else {
        $missingKind = @()
        foreach ($tool in @('docker', 'kind', 'kubectl', 'helm')) {
            if (-not (Test-CommandAvailable $tool)) { $missingKind += $tool }
        }

        if (-not $dockerAvailable) {
            if (-not [string]::IsNullOrWhiteSpace($dockerReason)) {
                $missingKind += $dockerReason
            }
        }

        if ($missingKind.Count -gt 0) {
            Add-Result -Name 'kind 2-replica smoke' -Status 'SKIP' -Detail ("missing prerequisites: " + ($missingKind -join '; '))
        }
        else {
            Invoke-Step -Name 'kind 2-replica smoke' -Action {
                $smoke = Join-Path $root 'deploy/kind/smoke.ps1'
                Invoke-Checked -FilePath 'powershell' -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $smoke) -Label 'kind smoke' | Out-Null
                'two-replica kind smoke completed'
            }
        }
    }
}
finally {
    Pop-Location
}

Write-Host ''
Write-Host 'Local verification summary:'
foreach ($result in $results) {
    Write-Host ("  {0,-7} {1}" -f $result.Status, $result.Name)
}

$failed = @($results | Where-Object { $_.Status -eq 'FAIL' })
if ($failed.Count -gt 0) {
    Write-Host "FAILED: $($failed.Count) check(s) failed."
    exit 1
}

$skipped = @($results | Where-Object { $_.Status -eq 'SKIP' })
Write-Host "Passed: $(@($results | Where-Object { $_.Status -eq 'PASS' }).Count); skipped: $($skipped.Count)."
exit 0
