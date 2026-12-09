<#
.SYNOPSIS
  Local development entry point for Triagent.
.PARAMETER Command
  doctor, verify, test, or a command that is implemented by a later backlog story.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('doctor', 'verify', 'up', 'down', 'reset', 'logs', 'test')]
    [string]$Command = 'doctor'
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Test-Command([string]$Name) {
    return [bool](Get-Command $Name -ErrorAction SilentlyContinue)
}

function Write-Check([string]$Label, [bool]$Passed, [string]$Detail) {
    $state = if ($Passed) { 'PASS' } else { 'FAIL' }
    $color = if ($Passed) { 'Green' } else { 'Red' }
    Write-Host ('[{0}] {1}: {2}' -f $state, $Label, $Detail) -ForegroundColor $color
}

function Test-FreePort([int]$Port) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
    try {
        $listener.Start()
        return $true
    }
    catch [System.Net.Sockets.SocketException] {
        return $false
    }
    finally {
        $listener.Stop()
    }
}

switch ($Command) {
    'doctor' {
        $failures = 0

        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        if ($dotnet) {
            $versionOutput = & dotnet --version 2>&1 | Out-String
            $version = $versionOutput.Trim()
            $validVersion = $LASTEXITCODE -eq 0 -and $version -match '^10\.'
            Write-Check '.NET SDK' $validVersion "version $version (10.x required)"
            if (-not $validVersion) { $failures++ }
        }
        else {
            Write-Check '.NET SDK' $false 'dotnet was not found on PATH (10.x required)'
            $failures++
        }

        foreach ($tool in @('node', 'npm', 'git')) {
            if (Test-Command $tool) {
                $toolVersion = (& $tool --version 2>&1 | Out-String).Trim()
                Write-Check $tool $true $toolVersion
            }
            else {
                Write-Check $tool $false 'not found on PATH'
                $failures++
            }
        }

        if (Test-Command 'docker') {
            $dockerInfo = & docker info --format '{{.ServerVersion}}' 2>&1 | Out-String
            $dockerRunning = $LASTEXITCODE -eq 0
            $dockerDetail = if ($dockerRunning) { "daemon version $($dockerInfo.Trim())" } else { 'CLI found, daemon is not running or unavailable' }
            Write-Check 'Docker Desktop' $dockerRunning $dockerDetail
            if (-not $dockerRunning) { $failures++ }
        }
        else {
            Write-Check 'Docker Desktop' $false 'docker CLI was not found on PATH'
            $failures++
        }

        if (Test-Command 'gh') {
            $ghVersion = (& gh --version 2>&1 | Select-Object -First 1)
            Write-Check 'GitHub CLI (optional)' $true $ghVersion
        }
        else {
            Write-Check 'GitHub CLI (optional)' $true 'not installed'
        }

        foreach ($port in @(8080, 5080, 5090, 5433)) {
            $free = Test-FreePort $port
            $detail = if ($free) { 'available' } else { 'already in use' }
            Write-Check "Port $port" $free $detail
            if (-not $free) { $failures++ }
        }

        if ($failures -gt 0) {
            Write-Host "Doctor found $failures required issue(s). Install or start the listed prerequisites, then run './scripts/dev.ps1 doctor' again." -ForegroundColor Red
            exit 1
        }

        Write-Host 'Doctor passed. Prerequisites and required ports are ready.' -ForegroundColor Green
    }
    'test' {
        Push-Location $repoRoot
        try {
            & dotnet test Triagent.sln --no-restore -m:1
            exit $LASTEXITCODE
        }
        finally {
            Pop-Location
        }
    }
    'verify' {
        $pendingDirectory = Join-Path $repoRoot 'evidence/_pending'
        New-Item -ItemType Directory -Path $pendingDirectory -Force | Out-Null
        $timestamp = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-dd-HHmmss')
        $logPath = Join-Path $pendingDirectory "$timestamp.log"
        $failed = $false
        $composeStarted = $false

        Start-Transcript -Path $logPath -Force | Out-Null
        try {
            Write-Host "Triagent Docker verification started at $([DateTimeOffset]::UtcNow.ToString('u'))"
            Write-Host "Output file: $logPath"

            if (-not (Test-Command 'docker')) {
                Write-Host 'FAIL Docker CLI was not found; Docker-dependent checks cannot run.' -ForegroundColor Red
                $failed = $true
            }
            else {
                Push-Location $repoRoot
                try {
                    $composeStarted = $true
                    & ./scripts/dev.ps1 up
                    if ($LASTEXITCODE -ne 0) { $failed = $true }

                    $integrationProject = Join-Path $repoRoot 'tests/Triagent.IntegrationTests/Triagent.IntegrationTests.csproj'
                    if (Test-Path -LiteralPath $integrationProject) {
                        Write-Host 'Running Testcontainers integration tests...'
                        & dotnet test $integrationProject --no-restore -m:1
                        if ($LASTEXITCODE -ne 0) { $failed = $true }
                    }
                    else {
                        Write-Host 'SKIP Testcontainers integration tests: project not scaffolded yet.'
                    }

                    $e2ePackage = Join-Path $repoRoot 'tests/e2e/package.json'
                    if (Test-Path -LiteralPath $e2ePackage) {
                        Write-Host 'Running Playwright E2E tests...'
                        Push-Location (Split-Path $e2ePackage -Parent)
                        try {
                            & npm ci
                            if ($LASTEXITCODE -eq 0) {
                                & npx playwright test
                                if ($LASTEXITCODE -ne 0) { $failed = $true }
                            }
                            else { $failed = $true }
                        }
                        finally { Pop-Location }
                    }
                    else {
                        Write-Host 'SKIP E2E checks: tests/e2e/package.json does not exist yet.'
                    }
                }
                finally { Pop-Location }
            }
        }
        catch {
            Write-Host "FAIL Verification command raised: $($_.Exception.Message)" -ForegroundColor Red
            $failed = $true
        }
        finally {
            if ($composeStarted -and (Test-Command 'docker')) {
                Push-Location $repoRoot
                try {
                    Write-Host 'Stopping Compose services...'
                    & docker compose --file deploy/docker-compose.yml down
                    if ($LASTEXITCODE -ne 0) { $failed = $true }
                }
                finally { Pop-Location }
            }
            Write-Host $(if ($failed) { 'Verification finished with failures.' } else { 'Verification finished successfully.' })
            Stop-Transcript | Out-Null
            $transcript = Get-Content -LiteralPath $logPath -Raw
            $transcript = [regex]::Replace($transcript, '(?m)[ \t]+(?=\r?$)', '')
            [System.IO.File]::WriteAllText($logPath, $transcript.TrimEnd() + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
        }

        Write-Host "Verification log: $logPath"
        if ($failed) { exit 1 }
        exit 0
    }
    'up' {
        if (-not (Test-Command 'docker')) {
            Write-Host '[FAIL] Docker Desktop: docker CLI was not found on PATH.' -ForegroundColor Red
            exit 1
        }
        Push-Location $repoRoot
        try {
            & docker compose --file deploy/docker-compose.yml up --build --detach --wait --wait-timeout 120
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            & ./scripts/smoke.ps1
            exit $LASTEXITCODE
        }
        finally {
            Pop-Location
        }
    }
    { $_ -in 'down', 'reset', 'logs' } {
        if (-not (Test-Command 'docker')) {
            Write-Host '[FAIL] Docker Desktop: docker CLI was not found on PATH.' -ForegroundColor Red
            exit 1
        }
        Push-Location $repoRoot
        try {
            $composeArgs = @('--file', 'deploy/docker-compose.yml')
            if ($Command -eq 'logs') { & docker compose @composeArgs logs --follow }
            elseif ($Command -eq 'reset') { & docker compose @composeArgs down --volumes }
            else { & docker compose @composeArgs down }
            exit $LASTEXITCODE
        }
        finally {
            Pop-Location
        }
    }
    default {
        Write-Host "The '$Command' command is not implemented yet. It will be added by a later backlog story." -ForegroundColor Yellow
        exit 1
    }
}
