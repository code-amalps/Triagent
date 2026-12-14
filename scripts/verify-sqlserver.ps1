#Requires -Version 5.1
<#
.SYNOPSIS
    Executes the SQL Server migration, backup and restore path against a real instance.

.DESCRIPTION
    This is the script used to record the P10c runbook execution. It creates a throwaway database
    (LocalDB by default), applies the SQL Server migration set through the API's --migrate mode,
    inserts a row, takes a backup, deletes the row, restores the backup and checks that the row is
    back. Every step fails the script when it does not produce the expected result.

    It requires a SQL Server instance (LocalDB on Windows is enough), sqlcmd, and a built API.

.PARAMETER Instance
    SQL Server instance. Defaults to (localdb)\MSSQLLocalDB.

.PARAMETER Database
    Throwaway database name.

.PARAMETER Keep
    Leave the database in place for inspection.

.EXAMPLE
    ./scripts/verify-sqlserver.ps1
#>
param(
    [string]$Instance = "(localdb)\MSSQLLocalDB",
    [string]$Database = "TokenGateVerify",
    [string]$Configuration = "Debug",
    [switch]$Keep
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src/TokenGate.Api"
$dll = Join-Path $project "bin/$Configuration/net10.0/TokenGate.Api.dll"
$backup = Join-Path $env:TEMP "tokengate-verify-$([Guid]::NewGuid().ToString('N')).bak"
$connection = "Server=$Instance;Database=$Database;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=60"

function Invoke-Sql([string]$query, [string]$target = $Database) {
    $output = & sqlcmd -S $Instance -d $target -E -b -h -1 -W -Q "SET NOCOUNT ON; $query"
    if ($LASTEXITCODE -ne 0) {
        throw "sqlcmd failed: $query"
    }

    return ($output | Out-String).Trim()
}

if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
    throw "sqlcmd is required."
}

if (-not (Test-Path $dll)) {
    Write-Host "Building the API in $Configuration ..."
    dotnet build $project --nologo -v q -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}

Write-Host "1/6 Resetting database $Database ..."
Invoke-Sql "IF DB_ID(N'$Database') IS NOT NULL BEGIN ALTER DATABASE [$Database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$Database]; END" "master"

$env:Database__Provider = "SqlServer"
$env:Database__ConnectionString = $connection

Write-Host "2/6 Applying SQL Server migrations ..."
dotnet $dll --migrate
if ($LASTEXITCODE -ne 0) { throw "Migration failed." }

$tables = [int](Invoke-Sql "SELECT COUNT(*) FROM sys.tables")
$migrations = [int](Invoke-Sql "SELECT COUNT(*) FROM __EFMigrationsHistory")
Write-Host "    tables=$tables migrations=$migrations"
if ($tables -ne 14 -or $migrations -ne 1) { throw "Unexpected schema: tables=$tables migrations=$migrations." }

Write-Host "3/6 Inserting a verification row ..."
Invoke-Sql "INSERT INTO Pricing (Deployment, InPer1MUsd, OutPer1MUsd, CachedInPer1MUsd, EffectiveFrom) VALUES (N'verify-row', 1.0, 2.0, NULL, SYSDATETIMEOFFSET())" | Out-Null
$inserted = [int](Invoke-Sql "SELECT COUNT(*) FROM Pricing WHERE Deployment = N'verify-row'")
if ($inserted -ne 1) { throw "Seed row was not inserted." }

Write-Host "4/6 Backing up to $backup ..."
dotnet $dll --backup $backup
if ($LASTEXITCODE -ne 0) { throw "Backup failed." }

Write-Host "5/6 Deleting the row and restoring ..."
Invoke-Sql "DELETE FROM Pricing WHERE Deployment = N'verify-row'" | Out-Null
$deleted = [int](Invoke-Sql "SELECT COUNT(*) FROM Pricing WHERE Deployment = N'verify-row'")
if ($deleted -ne 0) { throw "Verification row was not deleted." }
dotnet $dll --restore $backup --yes
if ($LASTEXITCODE -ne 0) { throw "Restore failed." }

Write-Host "6/6 Verifying the restored row ..."
$restored = [int](Invoke-Sql "SELECT COUNT(*) FROM Pricing WHERE Deployment = N'verify-row'")
if ($restored -ne 1) { throw "Restore verification failed: row count $restored." }

if (-not $Keep) {
    Invoke-Sql "IF DB_ID(N'$Database') IS NOT NULL BEGIN ALTER DATABASE [$Database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$Database]; END" "master" | Out-Null
    Remove-Item $backup -Force -ErrorAction SilentlyContinue
}

Write-Host "SQL Server verification passed: migrate, backup and restore."
