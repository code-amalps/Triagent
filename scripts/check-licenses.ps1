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

Get-ChildItem -Path $repoRoot -Filter '*.csproj' -Recurse | ForEach-Object {
    [xml]$project = Get-Content $_.FullName
    foreach ($reference in $project.SelectNodes("//*[local-name()='PackageReference']")) {
        $id = $reference.Include
        $version = $reference.Version
        if (-not $version) {
            $version = $project.SelectSingleNode("//*[local-name()='PackageVersion' and @Include='$id']").Version
        }

        $nuspecPath = Join-Path $env:USERPROFILE ".nuget/packages/$($id.ToLowerInvariant())/$version"
        $nuspec = Get-ChildItem -Path $nuspecPath -Filter '*.nuspec' -ErrorAction SilentlyContinue | Select-Object -First 1
        $license = 'UNDECLARED'
        if ($nuspec) {
            [xml]$metadata = Get-Content $nuspec.FullName
            $licenseNode = $metadata.SelectSingleNode("//*[local-name()='license']")
            if ($licenseNode -and $licenseNode.type -eq 'expression') {
                $license = $licenseNode.InnerText
            }
        }

        Write-Host "$id $version — $license"
        if ($license -notin $allowed) {
            Write-Error "Package '$id' has unapproved or undeclared license '$license'."
            $failed = $true
        }
    }
}

if (-not $failed) { Write-Host 'No unapproved NuGet package licenses found.' }

if ($failed) { exit 1 }
Write-Host 'All package licenses are in the allowlist.'
