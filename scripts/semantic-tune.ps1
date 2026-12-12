<#
.SYNOPSIS
    Runs the offline P8 semantic threshold tuner and trimming evaluation.

.PARAMETER Mode
    tune (default), trim, or all.

.EXAMPLE
    ./scripts/semantic-tune.ps1

.EXAMPLE
    ./scripts/semantic-tune.ps1 -Mode trim
#>
param(
    [ValidateSet('tune', 'trim', 'bench', 'all')]
    [string]$Mode = 'tune'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project src/TokenGate.Benchmark -c Release -- $Mode
    if ($LASTEXITCODE -ne 0) {
        throw "The tuning tool exited with code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}
