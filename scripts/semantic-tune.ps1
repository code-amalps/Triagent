<#
.SYNOPSIS
    Runs the offline P8 semantic threshold tuner and trimming evaluation.

.DESCRIPTION
    tune (default) sweeps thresholds over the labeled pair set. Without -Provider it uses the
    deterministic mock embedder and writes docs/benchmark/semantic-tuning.md and .csv. With a real
    provider it calls that embedding endpoint and writes the separate
    docs/benchmark/semantic-tuning-real.md and .csv so the committed mock report is not overwritten.

    Real provider settings come from environment variables:
      TOKENGATE_EMBEDDINGS_API_KEY (required)
      TOKENGATE_EMBEDDINGS_PROVIDER, _MODEL, _DEPLOYMENT, _DIMENSIONS
      TOKENGATE_EMBEDDINGS_BASE_URL (OpenAI-compatible) or _ENDPOINT (Azure OpenAI)
      TOKENGATE_EMBEDDINGS_API_VERSION (Azure OpenAI)
    The provider may also be passed with -Provider (mock, OpenAICompat or AzureOpenAI).

.PARAMETER Mode
    tune (default), trim, bench, or all.

.PARAMETER Provider
    Embedding provider for tune: mock (default), OpenAICompat, OpenAI or AzureOpenAI. Overrides
    TOKENGATE_EMBEDDINGS_PROVIDER.

.EXAMPLE
    ./scripts/semantic-tune.ps1

.EXAMPLE
    ./scripts/semantic-tune.ps1 -Mode trim

.EXAMPLE
    $env:TOKENGATE_EMBEDDINGS_API_KEY = '...'
    ./scripts/semantic-tune.ps1 -Provider OpenAICompat
#>
param(
    [ValidateSet('tune', 'trim', 'bench', 'all')]
    [string]$Mode = 'tune',
    [string]$Provider = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $arguments = @('run', '--project', 'src/TokenGate.Benchmark', '-c', 'Release', '--', $Mode)
    if (-not [string]::IsNullOrWhiteSpace($Provider)) {
        $arguments += @('--provider', $Provider)
    }

    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "The tuning tool exited with code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}
