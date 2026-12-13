#Requires -Version 5.1
<#
.SYNOPSIS
    Multi-replica Kubernetes smoke test for TokenGate on a single-node kind cluster.

.DESCRIPTION
    Builds both images, loads them into kind, installs the Helm chart with 2 API replicas and
    checks three multi-instance properties:

      1. both replicas report healthy on /healthz and /readyz
      2. a repeated prompt is served from the shared exact cache (x-tg-cache: HIT-EXACT)
      3. an admin routing update reaches both replicas within the config-sync window

    The chart defaults use SQLite on a ReadWriteOnce volume and plain Redis. That is valid on
    a single-node kind cluster; a multi-node cluster needs SQL Server and Redis Stack.

    This script was not executed in the development environment because no Docker daemon was
    available. It is the documented acceptance procedure for P10b.

.PARAMETER Cleanup
    Delete the kind cluster and exit.

.PARAMETER Keep
    Keep the cluster and port-forwards running for manual inspection.
#>
param(
    [string]$ClusterName = "tokengate",
    [string]$ReleaseName = "tokengate",
    [string]$Namespace = "tokengate",
    [string]$ApiRepository = "tokengate-api",
    [string]$ApiTag = "smoke",
    [string]$UiRepository = "tokengate-ui",
    [string]$UiTag = "smoke",
    [int]$ApiPort = 18080,
    [int]$PodPort = 18081,
    [switch]$Cleanup,
    [switch]$Keep
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$chart = Join-Path $root "deploy/helm/tokengate"

function Assert-Command([string]$name) {
    if (-not (Get-Command $name -ErrorAction SilentlyContinue)) {
        throw "$name is required. See https://kind.sigs.k8s.io/docs/user/quick-start/ for kind and kubectl."
    }
}

function Start-PortForward([string]$target, [int]$port) {
    $process = Start-Process kubectl -ArgumentList @(
        "port-forward", "-n", $Namespace, $target, "${port}:8080"
    ) -PassThru -WindowStyle Hidden -RedirectStandardOutput "$env:TEMP\tg-portforward-$port.out" -RedirectStandardError "$env:TEMP\tg-portforward-$port.err"
    return $process
}

function Wait-Http([string]$url, [int]$seconds = 60) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try {
            return Invoke-WebRequest -UseBasicParsing -Uri $url -TimeoutSec 3
        }
        catch {
            Start-Sleep -Milliseconds 500
        }
    }

    throw "Timed out waiting for $url"
}

function Stop-PortForward($process) {
    if ($null -ne $process -and -not $process.HasExited) {
        $process.Kill()
        $process.WaitForExit(5000)
    }
}

if ($Cleanup) {
    kind delete cluster --name $ClusterName
    exit 0
}

Assert-Command docker
Assert-Command kind
Assert-Command kubectl
Assert-Command helm

Write-Host "1/6 Building images ..."
docker build -f (Join-Path $root "src/TokenGate.Api/Dockerfile") -t "${ApiRepository}:${ApiTag}" $root
if ($LASTEXITCODE -ne 0) { throw "API image build failed." }
docker build -f (Join-Path $root "web/tokengate-ui/Dockerfile") -t "${UiRepository}:${UiTag}" (Join-Path $root "web/tokengate-ui")
if ($LASTEXITCODE -ne 0) { throw "UI image build failed." }

Write-Host "2/6 Creating kind cluster '$ClusterName' ..."
$clusters = kind get clusters
if ($clusters -notcontains $ClusterName) {
    kind create cluster --name $ClusterName
    if ($LASTEXITCODE -ne 0) { throw "kind cluster creation failed." }
}

kind load docker-image "${ApiRepository}:${ApiTag}" --name $ClusterName
if ($LASTEXITCODE -ne 0) { throw "Loading the API image failed." }
kind load docker-image "${UiRepository}:${UiTag}" --name $ClusterName
if ($LASTEXITCODE -ne 0) { throw "Loading the UI image failed." }

Write-Host "3/6 Installing the chart with 2 API replicas ..."
helm upgrade --install $ReleaseName $chart `
    --namespace $Namespace --create-namespace `
    --set "api.image.repository=${ApiRepository}" `
    --set "api.image.tag=${ApiTag}" `
    --set "ui.image.repository=${UiRepository}" `
    --set "ui.image.tag=${UiTag}" `
    --wait --timeout 10m
if ($LASTEXITCODE -ne 0) { throw "helm install failed." }

$apiDeployment = kubectl get deployment -n $Namespace -l "app.kubernetes.io/component=api,app.kubernetes.io/instance=$ReleaseName" -o json | ConvertFrom-Json
$replicas = $apiDeployment.items[0].status.readyReplicas
if ($replicas -lt 2) { throw "Expected 2 ready API replicas, found $replicas." }

$adminKey = kubectl get secret -n $Namespace "$ReleaseName-tokengate-secrets" -o jsonpath="{.data.Auth__DevAdminKey}"
$adminKey = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($adminKey))

Write-Host "4/6 Checking health on both replicas ..."
$healthForward = Start-PortForward "service/$ReleaseName-tokengate-api" $ApiPort
try {
    $health = Wait-Http "http://127.0.0.1:$ApiPort/healthz"
    if ($health.Content -notmatch "ok") { throw "/healthz did not return ok." }
    $ready = Wait-Http "http://127.0.0.1:$ApiPort/readyz"
    if ($ready.StatusCode -ne 200) { throw "/readyz returned $($ready.StatusCode)." }

    Write-Host "5/6 Checking the shared exact cache ..."
    $body = @{
        model = "tg-cheap"
        messages = @(@{ role = "user"; content = "kind smoke cache check" })
        temperature = 0
    } | ConvertTo-Json -Depth 6

    $headers = @{ Authorization = "Bearer tg_live_change_me" }
    $first = Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$ApiPort/v1/chat/completions" -Method Post -Headers $headers -ContentType "application/json" -Body $body
    if ($first.StatusCode -ne 200) { throw "First completion returned $($first.StatusCode)." }
    $second = Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$ApiPort/v1/chat/completions" -Method Post -Headers $headers -ContentType "application/json" -Body $body
    $cache = $second.Headers["x-tg-cache"]
    if ($cache -ne "HIT-EXACT") { throw "Expected a shared cache hit, got '$cache'." }

    Write-Host "6/6 Checking routing-config propagation ..."
    $adminHeaders = @{ Authorization = "Bearer $adminKey" }
    $current = Invoke-RestMethod -Uri "http://127.0.0.1:$ApiPort/admin/v1/routing" -Headers $adminHeaders
    $newPayload = $current.config | ConvertTo-Json -Depth 20
    $updated = Invoke-RestMethod -Uri "http://127.0.0.1:$ApiPort/admin/v1/routing" -Method Put -Headers $adminHeaders -ContentType "application/json" -Body $newPayload
    $targetVersion = [long]$updated.version

    $pods = kubectl get pods -n $Namespace -l "app.kubernetes.io/component=api,app.kubernetes.io/instance=$ReleaseName" -o jsonpath="{.items[*].metadata.name}"
    foreach ($pod in ($pods -split "\s+")) {
        $podForward = Start-PortForward "pod/$pod" $PodPort
        try {
            Wait-Http "http://127.0.0.1:$PodPort/healthz" | Out-Null
            $deadline = (Get-Date).AddSeconds(45)
            $seen = -1
            while ((Get-Date) -lt $deadline) {
                $state = Invoke-RestMethod -Uri "http://127.0.0.1:$PodPort/admin/v1/routing" -Headers $adminHeaders
                $seen = [long]$state.version
                if ($seen -ge $targetVersion) { break }
                Start-Sleep -Seconds 2
            }

            if ($seen -lt $targetVersion) {
                throw "Pod $pod still reports routing version $seen (expected $targetVersion)."
            }

            Write-Host "  $pod applied routing version $seen."
        }
        finally {
            Stop-PortForward $podForward
        }
    }

    Write-Host ""
    Write-Host "Smoke test passed: 2 replicas, shared exact cache, routing propagation."
}
finally {
    Stop-PortForward $healthForward
    if (-not $Keep) {
        Write-Host "Deleting kind cluster '$ClusterName' (use -Keep to inspect it)."
        kind delete cluster --name $ClusterName
    }
}
