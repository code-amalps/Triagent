<#
.SYNOPSIS
    Runs a repeatable HTTP load test against the gateway and records the result.

.DESCRIPTION
    Publishes the API in Release, starts it on loopback with SQLite, memory cache, the mock
    provider at zero latency and rate limiting disabled, then drives a closed-loop load
    generator against /v1/chat/completions. The measured throughput, latency percentiles and
    sampled API working set are written to docs/benchmark/load-test.md.

    These are single-machine loopback numbers with a mock provider. They show gateway
    overhead and stability, not production capacity.

.PARAMETER Duration
    Measured seconds after a 2 second warmup. Default 15.

.PARAMETER Concurrency
    Number of concurrent loopback clients. Default 24.

.PARAMETER Port
    Loopback port for the API. Default 5099.

.EXAMPLE
    ./scripts/loadtest.ps1
#>
param(
    [int]$Duration = 15,
    [int]$Concurrency = 24,
    [int]$Port = 5099
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $env:TEMP "tokengate-loadtest-$([Guid]::NewGuid().ToString('N'))"
$publish = Join-Path $work 'api'
$database = Join-Path $work 'tokengate.db'
$loadJson = Join-Path $work 'load.json'
$report = Join-Path $root 'docs/benchmark/load-test.md'
New-Item -ItemType Directory -Force -Path $work | Out-Null

$previous = @{}
$names = @(
    'ASPNETCORE_ENVIRONMENT',
    'ASPNETCORE_URLS',
    'Database__Provider',
    'Database__ConnectionString',
    'Database__AutoMigrate',
    'Redis__Enabled',
    'Cache__Enabled',
    'Cache__Provider',
    'Cache__OperationTimeoutMs',
    'RateLimit__Enabled',
    'Providers__Mock__DefaultLatencyMs',
    'Auth__DevTenantKey',
    'Auth__DevAdminKey',
    'Auth__DevTenantId',
    'Auth__DevTenantName'
)

function Save-Environment {
    foreach ($name in $names) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
}

function Restore-Environment {
    foreach ($name in $names) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
}

Push-Location $root
try {
    Write-Host "Publishing the API to $publish ..."
    dotnet publish src/TokenGate.Api/TokenGate.Api.csproj -c Release -o $publish --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    Save-Environment
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
    $env:Database__Provider = 'Sqlite'
    $env:Database__ConnectionString = "Data Source=$database"
    $env:Database__AutoMigrate = 'true'
    $env:Redis__Enabled = 'false'
    $env:Cache__Enabled = 'true'
    $env:Cache__Provider = 'Memory'
    $env:Cache__OperationTimeoutMs = '250'
    $env:RateLimit__Enabled = 'false'
    $env:Providers__Mock__DefaultLatencyMs = '0'
    $env:Auth__DevTenantKey = 'tg_live_dev_only_change_me'
    $env:Auth__DevAdminKey = 'tg_admin_dev_only_change_me'
    $env:Auth__DevTenantId = '01JDEV0000000000000000000'
    $env:Auth__DevTenantName = 'Demo'

    $apiOut = Join-Path $work 'api.out.log'
    $apiErr = Join-Path $work 'api.err.log'
    $api = Start-Process dotnet -ArgumentList @((Join-Path $publish 'TokenGate.Api.dll')) `
        -WorkingDirectory $publish `
        -PassThru -RedirectStandardOutput $apiOut -RedirectStandardError $apiErr
    Write-Host "API started as PID $($api.Id)."

    $baseUrl = "http://127.0.0.1:$Port"
    $ready = $false
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        try {
            $health = Invoke-RestMethod -Uri "$baseUrl/healthz" -TimeoutSec 2
            if ($health.status -eq 'ok') {
                $ready = $true
                break
            }
        }
        catch {
            Start-Sleep -Milliseconds 500
        }
    }

    if (-not $ready) {
        throw "The API did not become ready. Logs: $apiOut / $apiErr"
    }

    Write-Host "Driving $Duration s at concurrency $Concurrency ..."
    $load = Start-Process dotnet -ArgumentList @(
        'run', '--project', 'src/TokenGate.LoadTest', '-c', 'Release', '--',
        '--url', $baseUrl, '--key', 'tg_live_dev_only_change_me', '--model', 'tg-cheap',
        '--duration', $Duration, '--concurrency', $Concurrency, '--output', $loadJson
    ) -PassThru -RedirectStandardOutput (Join-Path $work 'load.out.log') `
        -RedirectStandardError (Join-Path $work 'load.err.log')

    $peakBytes = 0L
    while (-not $load.HasExited) {
        try {
            $api.Refresh()
            if ($api.WorkingSet64 -gt $peakBytes) {
                $peakBytes = $api.WorkingSet64
            }
        }
        catch {
            # The API can exit independently if the host is unhealthy; the JSON check catches it.
        }
        Start-Sleep -Milliseconds 250
    }

    $load.WaitForExit()
    $load.Refresh()
    $loadExit = if ($null -ne $load.ExitCode) { $load.ExitCode } else { 0 }
    if ($loadExit -ne 0 -or -not (Test-Path $loadJson)) {
        $tail = Get-Content (Join-Path $work 'load.err.log') -Tail 20 -ErrorAction SilentlyContinue
        $outTail = Get-Content (Join-Path $work 'load.out.log') -Tail 20 -ErrorAction SilentlyContinue
        throw "The load generator failed with exit code $loadExit.`n$($tail -join "`n")`n$($outTail -join "`n")`nLogs: $work"
    }

    $result = Get-Content $loadJson -Raw | ConvertFrom-Json
    if ($result.Errors -ne 0 -or $result.StatusCodes.ok -eq 0) {
        throw "The load generator reported $($result.Errors) errors and $($result.StatusCodes.ok) OK responses."
    }
    $dotnetVersion = (dotnet --version).Trim()
    $os = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
    $cpu = $env:PROCESSOR_IDENTIFIER
    $cores = [Environment]::ProcessorCount
    $peakMb = [Math]::Round($peakBytes / 1MB, 1)
    $latency = $result.LatencyMs

    $lines = @(
        '# P10 load test',
        '',
        'This record is produced by `./scripts/loadtest.ps1`, which publishes the API, starts it on',
        'loopback with SQLite, the in-memory cache, the mock provider at 0 ms latency and rate',
        'limiting disabled, and drives a closed-loop HTTP load generator against',
        '`POST /v1/chat/completions`. 70% of prompts repeat so the exact cache is exercised.',
        '',
        '**These are single-machine loopback numbers with a simulated provider.** They measure',
        'gateway overhead and stability, not production throughput or model latency. No TLS,',
        'container, multi-instance deployment or real provider is in the path.',
        '',
        '## Environment',
        '',
        "| Item | Value |",
        "|---|---|",
        "| Recorded at (UTC) | $($result.RecordedAt) |",
        "| OS | $os |",
        "| CPU | $cpu |",
        "| Logical processors | $cores |",
        "| .NET SDK | $dotnetVersion |",
        "| API | ``$($result.Url)`` |",
        "| Workload | ``$($result.Model)``, max_tokens 64, temperature 0 |",
        "| Concurrency | $($result.Concurrency) |",
        "| Measured duration | $($result.DurationSeconds) s (plus 2 s warmup) |",
        '',
        '## Results',
        '',
        '| Metric | Value |',
        '|---|---|',
        "| Requests | $($result.Requests) |",
        "| Throughput | $($result.RequestsPerSecond) req/s |",
        "| Errors | $($result.Errors) |",
        "| OK responses | $($result.StatusCodes.ok) |",
        "| Rate limited | $($result.StatusCodes.rate_limited) |",
        "| Other non-OK | $($result.StatusCodes.other) |",
        "| Mean latency | $($latency.mean) ms |",
        "| p50 latency | $($latency.p50) ms |",
        "| p90 latency | $($latency.p90) ms |",
        "| p95 latency | $($latency.p95) ms |",
        "| p99 latency | $($latency.p99) ms |",
        "| Max latency | $($latency.max) ms |",
        "| Sampled peak API working set | $peakMb MB |",
        '',
        'Latency is end-to-end HTTP time on loopback; it includes the gateway pipeline, SQLite',
        'writes through the bounded channel and the zero-latency mock. The working set is sampled',
        'every 250 ms, so the true peak can be slightly higher.',
        '',
        '## Limitations',
        '',
        '- A single process on one machine; no network, proxy, TLS or container overhead is measured.',
        '- The mock provider returns immediately, so provider latency and streaming backpressure are absent.',
        '- Rate limiting is disabled to measure the full pipeline; the rate-limit path is covered by tests.',
        '- The cache is warm from the same prompt pool, which is the intended cache-on workload; a cold',
        '  cache run and a real-provider run would produce different latency and cost numbers.',
        '',
        "Re-run with ``./scripts/loadtest.ps1 -Duration $Duration -Concurrency $Concurrency``."
    )

    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($report, ($lines -join "`r`n") + "`r`n", $utf8)
    Write-Host "Wrote $report"
    $succeeded = $true
}
finally {
    if ($api -and -not $api.HasExited) {
        try {
            $api.Kill()
            $api.WaitForExit(5000)
        }
        catch {
            # Best effort cleanup.
        }
    }

    Restore-Environment
    Pop-Location
    if ($succeeded) {
        Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
    }
}
