<#
.SYNOPSIS
    Reproduces the P9 benchmark.

.DESCRIPTION
    mock (default) replays the gateway pipeline over the synthetic W1/W2/W3 workloads and writes
    docs/benchmark/REPORT.md, the CSVs and the SVG charts. real probes a running gateway with an
    OpenAI-compatible deployment and writes docs/benchmark/real-run.csv, stopping before the hard
    spend cap.

.PARAMETER Mode
    mock or real.

.PARAMETER MaxCost
    Hard spend cap in USD for the real probe. Default 0.50.

.PARAMETER PerWorkload
    Requests per workload per condition for the real probe. Default 25.

.EXAMPLE
    ./scripts/bench.ps1

.EXAMPLE
    ./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25
#>
param(
    [ValidateSet('mock', 'real')]
    [string]$Mode = 'mock',
    [decimal]$MaxCost = 0.50,
    [int]$PerWorkload = 25
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if ($Mode -eq 'real') {
        Write-Host "Real run: cap $MaxCost USD, $PerWorkload requests per workload per condition."
        dotnet run --project src/TokenGate.Benchmark -c Release -- real --max-cost $MaxCost --per-workload $PerWorkload
    }
    else {
        dotnet run --project src/TokenGate.Benchmark -c Release -- bench
    }

    if ($LASTEXITCODE -ne 0) {
        throw "The benchmark tool exited with code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}
