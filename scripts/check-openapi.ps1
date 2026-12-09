[CmdletBinding()]
param([switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repoRoot 'src/Triagent.Api/Triagent.Api.csproj'
$generated = Join-Path $repoRoot 'src/Triagent.Api/obj/openapi/triagent_v1.json'
$committed = Join-Path $repoRoot 'docs/openapi/triagent.v1.json'

if (-not $NoBuild) {
    Push-Location $repoRoot
    try {
        & dotnet build $project --configuration Release --no-restore -m:1
        if ($LASTEXITCODE -ne 0) { throw "OpenAPI build failed with exit code $LASTEXITCODE." }
    }
    finally { Pop-Location }
}

if (-not (Test-Path -LiteralPath $generated -PathType Leaf)) { throw "Generated OpenAPI file was not found at '$generated'. Run the Release API build first." }
if (-not (Test-Path -LiteralPath $committed -PathType Leaf)) { throw "Committed OpenAPI file was not found at '$committed'. Run './scripts/update-openapi.ps1'." }

$generatedText = [regex]::Replace((Get-Content -LiteralPath $generated -Raw), "`r`n?", "`n").Trim()
$committedText = [regex]::Replace((Get-Content -LiteralPath $committed -Raw), "`r`n?", "`n").Trim()
if ($generatedText -cne $committedText) {
    throw "OpenAPI contract drift detected. Run './scripts/update-openapi.ps1' and commit docs/openapi/triagent.v1.json."
}
Write-Host 'OpenAPI drift check passed.'
