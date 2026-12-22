[CmdletBinding()]
param([switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repoRoot 'src/Triagent.MockSystems/Triagent.MockSystems.csproj'
$generated = Join-Path $repoRoot 'src/Triagent.MockSystems/obj/openapi/mock_systems_v1.json'
$committed = Join-Path $repoRoot 'docs/openapi/mock-systems.v1.json'

if (-not $NoBuild) {
    Push-Location $repoRoot
    try {
        & dotnet build $project --configuration Release --no-restore -m:1
        if ($LASTEXITCODE -ne 0) { throw "MockSystems OpenAPI build failed with exit code $LASTEXITCODE." }
    }
    finally { Pop-Location }
}
if (-not (Test-Path -LiteralPath $generated -PathType Leaf)) { throw "Generated OpenAPI file was not found at '$generated'. Build the project first." }
if (-not (Test-Path -LiteralPath $committed -PathType Leaf)) { throw "Committed MockSystems OpenAPI file was not found at '$committed'. Run './scripts/update-mock-systems-openapi.ps1'." }
$generatedText = [regex]::Replace((Get-Content -LiteralPath $generated -Raw), "`r`n?", "`n").Trim()
$committedText = [regex]::Replace((Get-Content -LiteralPath $committed -Raw), "`r`n?", "`n").Trim()
if ($generatedText -cne $committedText) { throw "MockSystems OpenAPI drift detected. Run './scripts/update-mock-systems-openapi.ps1' and commit docs/openapi/mock-systems.v1.json." }
Write-Host 'MockSystems OpenAPI drift check passed.'
