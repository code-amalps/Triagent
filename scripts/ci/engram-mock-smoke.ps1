#Requires -Version 5.1
<#
.SYNOPSIS
    End-to-end mock-provider test of the P11 Engram joint-benchmark scaffolding.

.DESCRIPTION
    Starts a temporary TokenGate API with the mock provider, creates the engram-bench tenant and
    E0/E1 keys through scripts/engram-bench.ps1, sends one E0/E1 request per example task with
    task/attempt tags, records simulated outcome rows from the HTTP status and measured wall time,
    collects the admin request export, and runs the report generator into docs/benchmark/engram-mock.

    The report is a MOCK/SCAFFOLD run. It validates the task format, attribution, queries and report
    pipeline only and is not evidence of Engram's effect. Engram is not installed or called.
#>
param(
    [string]$Tasks = 'bench/engram/tasks/tasks.example.json'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $root

function Wait-Http([string]$Url, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    $last = 'no response'
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $Url -TimeoutSec 3
            if ($response.StatusCode -ge 200 -and $response.StatusCode -lt 400) {
                return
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

$runDirectory = Join-Path $root 'artifacts/engram/mock-run'
$credentialsPath = Join-Path $root 'artifacts/engram/mock-credentials.json'
$reportDirectory = Join-Path $root 'docs/benchmark/engram-mock'
$reportMarkdown = Join-Path $root 'docs/benchmark/engram-mock.md'
New-Item -ItemType Directory -Force -Path $runDirectory | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $credentialsPath) | Out-Null
Remove-Item -LiteralPath $credentialsPath -ErrorAction SilentlyContinue

$settings = Get-Content -LiteralPath (Join-Path $root 'src/TokenGate.Api/appsettings.json') -Raw | ConvertFrom-Json
$adminKey = [string]$settings.Auth.DevAdminKey
$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
$listener.Stop()
$baseUrl = "http://127.0.0.1:$port"

$tempDb = Join-Path $env:TEMP ("tokengate-engram-mock-" + [guid]::NewGuid().ToString('N') + '.db')
$apiLog = Join-Path $runDirectory 'api.log'
$apiError = Join-Path $runDirectory 'api-error.log'
$process = $null
$previousDatabase = $env:Database__ConnectionString
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousMockLatency = $env:Providers__Mock__DefaultLatencyMs

try {
    Write-Host 'Building TokenGate.Api (Release) ...'
    & dotnet build src/TokenGate.Api/TokenGate.Api.csproj -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build exited with code $LASTEXITCODE."
    }

    $env:Database__ConnectionString = "Data Source=$tempDb"
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Providers__Mock__DefaultLatencyMs = '5'
    $dll = Join-Path $root 'src/TokenGate.Api/bin/Release/net10.0/TokenGate.Api.dll'
    $process = Start-Process -FilePath 'dotnet' -ArgumentList @("`"$dll`"", '--urls', $baseUrl) `
        -WorkingDirectory (Join-Path $root 'src/TokenGate.Api') `
        -RedirectStandardOutput $apiLog -RedirectStandardError $apiError `
        -WindowStyle Hidden -PassThru

    Wait-Http "$baseUrl/healthz" 90
    Write-Host "Mock TokenGate API ready at $baseUrl"

    Write-Host 'Preparing engram-bench tenant and E0/E1 keys ...'
    & (Join-Path $root 'scripts/engram-bench.ps1') -Mode prepare `
        -BaseUrl $baseUrl -AdminKey $adminKey -CredentialsPath $credentialsPath | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "engram-bench prepare exited with code $LASTEXITCODE."
    }

    $credentials = Get-Content -LiteralPath $credentialsPath -Raw | ConvertFrom-Json
    $tenantId = [string]$credentials.tenantId
    $taskSet = Get-Content -LiteralPath (Join-Path $root $Tasks) -Raw | ConvertFrom-Json
    $outcomeLines = New-Object System.Collections.Generic.List[string]
    $outcomeLines.Add('taskId,condition,attempt,success,wallTimeSeconds,notes')

    foreach ($task in $taskSet.tasks) {
        foreach ($condition in @('E0', 'E1')) {
            $key = if ($condition -eq 'E0') { [string]$credentials.keyE0 } else { [string]$credentials.keyE1 }
            $filler = if ($condition -eq 'E0') {
                ' Repository context line with module, endpoint, test fixture and configuration detail.'
            }
            else {
                ' Short context.'
            }
            $prompt = [string]$task.prompt + $filler
            $body = @{
                model = 'tg-cheap'
                temperature = 0
                max_tokens = 32
                messages = @(@{ role = 'user'; content = $prompt })
            } | ConvertTo-Json -Depth 6
            $headers = @{
                Authorization = "Bearer $key"
                'x-tg-tags' = "engram,task=$($task.id),attempt=1"
                'x-tg-feature' = 'engram-scaffold'
            }
            $watch = [System.Diagnostics.Stopwatch]::StartNew()
            $success = $false
            try {
                $response = Invoke-WebRequest -UseBasicParsing -Uri "$baseUrl/v1/chat/completions" `
                    -Method Post -Headers $headers -ContentType 'application/json' -Body $body -TimeoutSec 30
                $success = $response.StatusCode -eq 200
            }
            catch {
                Write-Warning "Request failed for $($task.id) $condition`: $($_.Exception.Message)"
            }
            finally {
                $watch.Stop()
            }
            $seconds = ($watch.Elapsed.TotalSeconds).ToString('0.000000', [Globalization.CultureInfo]::InvariantCulture)
            $outcomeLines.Add("$($task.id),$condition,1,$($success.ToString().ToLowerInvariant()),$seconds,mock provider scaffold")
        }
    }

    $outcomesPath = Join-Path $runDirectory 'outcomes.csv'
    [IO.File]::WriteAllText($outcomesPath, ($outcomeLines -join "`n") + "`n", (New-Object System.Text.UTF8Encoding($false)))

    $required = $taskSet.tasks.Count * 2
    Write-Host "Waiting for the async writer to persist $required mock requests ..."
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        $summary = Invoke-RestMethod -Uri "$baseUrl/admin/v1/usage/summary?tenant=$([uri]::EscapeDataString($tenantId))" `
            -Headers @{ Authorization = "Bearer $adminKey" }
        if ([long]$summary.requests -ge $required) { break }
        Start-Sleep -Milliseconds 500
    }
    if ([long]$summary.requests -lt $required) {
        throw "Expected at least $required persisted requests, found $($summary.requests)."
    }

    Write-Host 'Collecting request export ...'
    & (Join-Path $root 'scripts/engram-bench.ps1') -Mode collect `
        -BaseUrl $baseUrl -AdminKey $adminKey -OutDirectory $runDirectory `
        -CredentialsPath $credentialsPath | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "engram-bench collect exited with code $LASTEXITCODE."
    }

    Write-Host 'Generating mock/scaffold report ...'
    & (Join-Path $root 'scripts/engram-bench.ps1') -Mode report `
        -Tasks $Tasks -OutDirectory $runDirectory -Outcomes $outcomesPath `
        -OutputDirectory $reportDirectory `
        -Label 'mock provider scaffold (simulated agent outcomes; not Engram)' -Mock | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "engram-bench report exited with code $LASTEXITCODE."
    }

    Copy-Item -LiteralPath (Join-Path $reportDirectory 'report.md') -Destination $reportMarkdown -Force
    Remove-Item -LiteralPath (Join-Path $reportDirectory 'report.md') -Force
    Write-Host "Wrote $reportMarkdown (mock/scaffold only)."
}
finally {
    if ($null -ne $process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    }
    $env:Database__ConnectionString = $previousDatabase
    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
    $env:Providers__Mock__DefaultLatencyMs = $previousMockLatency
    foreach ($suffix in @('', '-shm', '-wal')) {
        Remove-Item -LiteralPath ($tempDb + $suffix) -ErrorAction SilentlyContinue
    }
}
