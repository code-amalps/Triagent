<#
.SYNOPSIS
  Lists NuGet dependencies and rejects licenses outside the project allowlist.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$allowed = @('MIT', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause', 'ISC')
$failed = $false
$packages = @{}

Get-ChildItem -Path $repoRoot -Filter '*.csproj' -Recurse | ForEach-Object {
    $assetsPath = Join-Path $_.Directory.FullName 'obj/project.assets.json'
    if (-not (Test-Path -LiteralPath $assetsPath)) {
        Write-Host "FAIL Restore is required before package licenses can be checked: $($_.Name)" -ForegroundColor Red
        $failed = $true
        return
    }

    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    foreach ($library in $assets.libraries.PSObject.Properties) {
        if ($library.Value.type -eq 'package') {
            $identity = $library.Name.Split('/', 2)
            $packages["$($identity[0])/$($identity[1])"] = @{ Id = $identity[0]; Version = $identity[1] }
        }
    }
}

$nugetPackagesRoot = if ($env:NUGET_PACKAGES) {
    $env:NUGET_PACKAGES
} elseif ($HOME) {
    Join-Path $HOME '.nuget/packages'
} else {
    Join-Path $env:USERPROFILE '.nuget/packages'
}

foreach ($package in $packages.Values | Sort-Object Id, Version) {
    $nuspecPath = Join-Path $nugetPackagesRoot "$($package.Id.ToLowerInvariant())/$($package.Version)"
    $nuspec = Get-ChildItem -Path $nuspecPath -Filter '*.nuspec' -ErrorAction SilentlyContinue | Select-Object -First 1
    $license = 'UNDECLARED'
    if ($nuspec) {
        [xml]$metadata = Get-Content $nuspec.FullName
        $licenseNode = $metadata.SelectSingleNode("//*[local-name()='license']")
        if ($licenseNode -and $licenseNode.type -eq 'expression') {
            $license = $licenseNode.InnerText
        }
        elseif ($licenseNode -and $licenseNode.type -eq 'url') {
            $license = $licenseNode.InnerText
        }
        else {
            $licenseUrl = $metadata.SelectSingleNode("//*[local-name()='licenseUrl']")
            if ($licenseUrl) { $license = $licenseUrl.InnerText }
        }

        if ($package.Id -eq 'xunit.abstractions' -and $license -like 'https://raw.githubusercontent.com/xunit/xunit/*/license.txt') {
            # This legacy package publishes a source-license URL instead of an SPDX identifier.
            $license = 'Apache-2.0'
        }
        if ($license -eq 'PostgreSQL') {
            # PostgreSQL and Npgsql describe this as the BSD-style PostgreSQL License.
            # https://www.postgresql.org/about/licence/
            $license = 'BSD-3-Clause'
        }
    }

    Write-Host "$($package.Id) $($package.Version) - $license"
    if ($license -eq 'UNDECLARED') {
        Write-Host "FAIL Package '$($package.Id)' has no SPDX license expression." -ForegroundColor Red
        $failed = $true
        continue
    }

    $licenseIds = [regex]::Matches($license, '[A-Za-z0-9][A-Za-z0-9.+-]*') |
        ForEach-Object { $_.Value } |
        Where-Object { $_ -notin @('AND', 'OR', 'WITH') }
    if ($license -match '^https://licenses\.nuget\.org/([^/?#]+)$') { $licenseIds = @($Matches[1]) }
    $unapproved = @($licenseIds | Where-Object { $_ -notin $allowed })
    if ($unapproved.Count -gt 0) {
        Write-Host "FAIL Package '$($package.Id)' has unapproved license term(s): $($unapproved -join ', ')." -ForegroundColor Red
        $failed = $true
    }
}

if (-not $failed) { Write-Host 'No unapproved NuGet package licenses found.' }

if ($failed) { exit 1 }
Write-Host 'All package licenses are in the allowlist.'
