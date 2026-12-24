<#
.SYNOPSIS
  Checks web, API, and MockSystems endpoints after Compose startup.
#>
[CmdletBinding()]
param(
    [int]$Attempts = 24,
    [int]$IntervalSeconds = 5
)

$ErrorActionPreference = 'Stop'
$checks = @(
    @{ Name = 'web'; Uri = 'http://localhost:8080/' },
    @{ Name = 'api'; Uri = 'http://localhost:5080/health/ready' },
    @{ Name = 'mock-systems'; Uri = 'http://localhost:5090/health/ready' }
)
$failed = $false

foreach ($check in $checks) {
    $healthy = $false
    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        try {
            $response = Invoke-WebRequest -Uri $check.Uri -TimeoutSec 3 -UseBasicParsing
            if ($response.StatusCode -eq 200) {
                $healthy = $true
                break
            }
        }
        catch {
            if ($attempt -lt $Attempts) { Start-Sleep -Seconds $IntervalSeconds }
        }
    }

    if ($healthy) {
        Write-Host "PASS $($check.Name) $($check.Uri)"
    }
    else {
        Write-Host "FAIL $($check.Name) $($check.Uri) did not return HTTP 200" -ForegroundColor Red
        $failed = $true
    }
}

if ($failed) { exit 1 }
Write-Host 'Compose smoke checks passed.'
