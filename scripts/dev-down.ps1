#Requires -Version 5.1
<#
.SYNOPSIS
Stops local TokenGate dependencies.
#>
param(
    [switch]$RemoveVolumes
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$compose = Join-Path $root "deploy/docker-compose.yml"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Write-Warning "Docker is not available; nothing to stop."
    return
}

$args = @("compose", "-f", $compose, "down")
if ($RemoveVolumes) { $args += "-v" }
& docker @args
