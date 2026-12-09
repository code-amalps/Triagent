[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repoRoot 'src/Triagent.Api/Triagent.Api.csproj'
$generated = Join-Path $repoRoot 'src/Triagent.Api/obj/openapi/triagent_v1.json'
$destinationDirectory = Join-Path $repoRoot 'docs/openapi'
$destination = Join-Path $destinationDirectory 'triagent.v1.json'

Push-Location $repoRoot
try {
    & dotnet build $project --configuration Release --no-restore -m:1
    if ($LASTEXITCODE -ne 0) { throw "OpenAPI build failed with exit code $LASTEXITCODE." }
}
finally { Pop-Location }

if (-not (Test-Path -LiteralPath $generated -PathType Leaf)) {
    throw "Generated OpenAPI file was not found at '$generated'."
}
New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
Copy-Item -LiteralPath $generated -Destination $destination -Force
Write-Host "Updated $destination"
