#Requires -Version 5.1
<#
.SYNOPSIS
    Takes a consistent on-demand backup of the TokenGate database.

.DESCRIPTION
    Runs the API host in backup mode. SQLite uses VACUUM INTO, which is consistent while the API
    is still serving traffic. SQL Server uses BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM.

    Managed Azure SQL does not allow BACKUP DATABASE; use the platform's automated backups or
    export a .bacpac instead. The target path for SQL Server is resolved on the database server,
    not on the machine running this script.

.PARAMETER Provider
    Sqlite or SqlServer. Matches Database:Provider.

.PARAMETER ConnectionString
    Database connection string. Prefer the environment variable
    TOKENGATE_DB_CONNECTION so the value does not appear in shell history.

.PARAMETER Output
    Backup file. Defaults to backups/tokengate-<timestamp>.db or .bak.

.PARAMETER Force
    Replace an existing backup file.

.EXAMPLE
    ./scripts/db-backup.ps1 -Provider Sqlite -ConnectionString "Data Source=App_Data/tokengate.db"

.EXAMPLE
    ./scripts/db-backup.ps1 -Provider SqlServer `
      -ConnectionString "Server=(localdb)\MSSQLLocalDB;Database=TokenGate;Trusted_Connection=True" `
      -Output "$env:TEMP/tokengate.bak"
#>
param(
    [ValidateSet("Sqlite", "SqlServer")]
    [string]$Provider = "Sqlite",
    [string]$ConnectionString = $env:TOKENGATE_DB_CONNECTION,
    [string]$Output,
    [string]$Configuration = "Debug",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    $ConnectionString = if ($Provider -eq "Sqlite") {
        "Data Source=App_Data/tokengate.db"
    } else {
        throw "Pass -ConnectionString or set TOKENGATE_DB_CONNECTION."
    }
}

if ([string]::IsNullOrWhiteSpace($Output)) {
    $extension = if ($Provider -eq "Sqlite") { "db" } else { "bak" }
    $Output = Join-Path $root "backups/tokengate-$(Get-Date -Format 'yyyyMMdd-HHmmss').$extension"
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

$arguments = @($dll, "--backup", $Output)
if ($Force) { $arguments += "--force" }
dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "Backup failed with exit code $LASTEXITCODE." }

Get-Item $Output | Select-Object FullName, Length, LastWriteTime
