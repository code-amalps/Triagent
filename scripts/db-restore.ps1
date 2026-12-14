#Requires -Version 5.1
<#
.SYNOPSIS
    Restores a TokenGate database backup. This is destructive.

.DESCRIPTION
    Verifies the backup before replacing the live database. SQLite copies the verified file over
    the configured database path, so stop the API first. SQL Server issues RESTORE DATABASE with
    REPLACE from the master database; the target database is dropped and recreated from the backup.

    Always take a fresh backup immediately before a restore.

.PARAMETER Provider
    Sqlite or SqlServer. Matches Database:Provider.

.PARAMETER ConnectionString
    Connection string for the live database. Prefer TOKENGATE_DB_CONNECTION.

.PARAMETER InputPath
    Backup file to restore.

.PARAMETER Yes
    Skip the interactive confirmation. Required for automation.

.EXAMPLE
    ./scripts/db-restore.ps1 -Provider Sqlite -ConnectionString "Data Source=App_Data/tokengate.db" `
      -InputPath backups/tokengate-20261214-101500.db

.EXAMPLE
    ./scripts/db-restore.ps1 -Provider SqlServer `
      -ConnectionString "Server=(localdb)\MSSQLLocalDB;Database=TokenGate;Trusted_Connection=True" `
      -InputPath "$env:TEMP/tokengate.bak" -Yes
#>
param(
    [ValidateSet("Sqlite", "SqlServer")]
    [string]$Provider = "Sqlite",
    [string]$ConnectionString = $env:TOKENGATE_DB_CONNECTION,
    [Parameter(Mandatory = $true)]
    [string]$InputPath,
    [string]$Configuration = "Debug",
    [switch]$Yes
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    throw "Pass -ConnectionString or set TOKENGATE_DB_CONNECTION."
}

if (-not (Test-Path $InputPath)) {
    throw "Backup not found: $InputPath"
}

if (-not $Yes) {
    Write-Host "This replaces the live $Provider database."
    Write-Host "  from: $InputPath"
    $answer = Read-Host "Type 'restore' to continue"
    if ($answer -ne "restore") {
        Write-Host "Restore cancelled."
        exit 1
    }
}

$project = Join-Path $root "src/TokenGate.Api"
$dll = Join-Path $project "bin/$Configuration/net10.0/TokenGate.Api.dll"
if (-not (Test-Path $dll)) {
    Write-Host "Building the API in $Configuration ..."
    dotnet build $project --nologo -v q -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}

$env:Database__Provider = $Provider
$env:Database__ConnectionString = $ConnectionString

dotnet $dll --restore $InputPath --yes
if ($LASTEXITCODE -ne 0) { throw "Restore failed with exit code $LASTEXITCODE." }
