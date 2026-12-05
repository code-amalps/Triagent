#Requires -Version 7.0
<#
.SYNOPSIS
Starts local dependencies and runs the TokenGate API.
#>
param(
    [switch]$NoRun,
    [switch]$SqlServer
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$compose = Join-Path $root "deploy/docker-compose.yml"

if (Get-Command docker -ErrorAction SilentlyContinue) {
    $services = @("redis")
    if ($SqlServer) { $services += "sqlserver" }
    Write-Host "Starting docker services: $($services -join ', ')"
    docker compose -f $compose --profile sqlserver up -d @services
} else {
    Write-Warning "Docker is not available. The API will start with the in-memory cache and SQLite database."
}

if (-not $NoRun) {
    Write-Host "Starting TokenGate API on http://localhost:8080"
    dotnet run --project (Join-Path $root "src/TokenGate.Api") --urls http://localhost:8080
}
