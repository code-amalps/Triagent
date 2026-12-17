<#
.SYNOPSIS
    Reproduces the P9 mock benchmark, projects or executes the capped real probe, and
    analyses the human spot-check sheet.

.DESCRIPTION
    mock (default) replays the gateway pipeline over the synthetic W1/W2/W3 workloads and writes
    docs/benchmark/REPORT.md, the CSVs and the SVG charts.

    real requires an explicit environment gate:
      BENCH_SPEND_CAP_USD
      TOKENGATE_BENCH_BASE_URL, TOKENGATE_BENCH_API_KEY
      TOKENGATE_BENCH_PREMIUM_MODEL, TOKENGATE_BENCH_AUTO_MODEL
      TOKENGATE_BENCH_JUDGE_MODEL (or -JudgeModel)
    It always prints a worst-case cost projection first. Without -Confirm it is a dry run and
    sends no requests; -Confirm executes the capped run and writes docs/benchmark/real-run.csv,
    real-run.md, real-observations.jsonl and a 50-item real-spot-check.csv. -Resume skips rows
    that already completed.

    spot-check reads docs/benchmark/real-spot-check.csv and writes
    docs/benchmark/real-spot-check-agreement.md.

.PARAMETER Mode
    mock, real or spot-check.

.PARAMETER MaxCost
    Optional USD cap for a real run. Defaults to BENCH_SPEND_CAP_USD and may not exceed it.

.PARAMETER PerWorkload
    Requests per workload per condition for the real probe. Default 25.

.PARAMETER JudgeModel
    Optional judge deployment override; defaults to TOKENGATE_BENCH_JUDGE_MODEL. It must be
    distinct from the served models.

.PARAMETER Confirm
    Execute the real run. Without this switch the command only prints the dry-run projection.

.PARAMETER Resume
    Resume a real run from docs/benchmark/real-run.csv by skipping completed rows.

.EXAMPLE
    ./scripts/bench.ps1

.EXAMPLE
    ./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25

.EXAMPLE
    ./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25 -Confirm

.EXAMPLE
    ./scripts/bench.ps1 -Mode spot-check
#>
param(
    [ValidateSet('mock', 'real', 'spot-check')]
    [string]$Mode = 'mock',
    [decimal]$MaxCost = 0,
    [int]$PerWorkload = 25,
    [string]$JudgeModel = '',
    [switch]$Confirm,
    [switch]$Resume
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if ($Mode -eq 'real') {
        $required = @(
            'BENCH_SPEND_CAP_USD',
            'TOKENGATE_BENCH_BASE_URL',
            'TOKENGATE_BENCH_API_KEY',
            'TOKENGATE_BENCH_PREMIUM_MODEL',
            'TOKENGATE_BENCH_AUTO_MODEL'
        )
        $missing = @($required | Where-Object { [string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_)) })
        $judge = if (-not [string]::IsNullOrWhiteSpace($JudgeModel)) {
            $JudgeModel
        }
        else {
            [Environment]::GetEnvironmentVariable('TOKENGATE_BENCH_JUDGE_MODEL')
        }

        if ([string]::IsNullOrWhiteSpace($judge)) {
            $missing += 'TOKENGATE_BENCH_JUDGE_MODEL (or -JudgeModel)'
        }

        if ($missing.Count -gt 0) {
            throw "Real mode requires an explicit environment gate. Missing: $($missing -join ', '). See the parameter help for the full list."
        }

        $envCap = [decimal]0
        if (-not [decimal]::TryParse(
                [Environment]::GetEnvironmentVariable('BENCH_SPEND_CAP_USD'),
                [Globalization.NumberStyles]::Number,
                [Globalization.CultureInfo]::InvariantCulture,
                [ref]$envCap) -or $envCap -le 0) {
            throw "BENCH_SPEND_CAP_USD must be a positive USD amount (for example 0.50)."
        }

        $cap = if ($MaxCost -gt 0) { $MaxCost } else { $envCap }
        if ($cap -gt $envCap) {
            throw "-MaxCost $cap exceeds the BENCH_SPEND_CAP_USD ceiling of $envCap."
        }

        $premium = [Environment]::GetEnvironmentVariable('TOKENGATE_BENCH_PREMIUM_MODEL')
        $auto = [Environment]::GetEnvironmentVariable('TOKENGATE_BENCH_AUTO_MODEL')
        if ($judge -ieq $premium -or $judge -ieq $auto) {
            throw "The judge model '$judge' must be distinct from the served models ('$premium', '$auto')."
        }

        $capText = $cap.ToString([Globalization.CultureInfo]::InvariantCulture)
        Write-Host "Real mode cap: $cap USD (ceiling $envCap), $PerWorkload requests per workload per condition, judge $judge."
        $arguments = @(
            'run', '--project', 'src/TokenGate.Benchmark', '-c', 'Release', '--',
            'real', '--max-cost', $capText, '--per-workload', "$PerWorkload", '--judge-model', $judge
        )
        if ($Resume) { $arguments += '--resume' }
        if ($Confirm) {
            $arguments += '--execute'
        }
        else {
            Write-Host 'Dry run: no requests will be sent until -Confirm is supplied.'
        }

        & dotnet @arguments
    }
    elseif ($Mode -eq 'spot-check') {
        dotnet run --project src/TokenGate.Benchmark -c Release -- spot-check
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
