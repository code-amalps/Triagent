#Requires -Version 5.1
<#
.SYNOPSIS
    Checks repository links, relative documentation links and unresolved README markers.

.DESCRIPTION
    The offline checks always run. They verify that:
      - every reference to this repository uses its actual GitHub slug (code-amalps/Triagent);
      - repository file links on development/main point at files that exist;
      - markdown relative links and images resolve to files in the checkout;
      - no unresolved README placeholder marker remains in a tracked file.

    With -Online, the distinct public repository URLs found in the repository are also
    requested over HTTPS. External third-party links are not requested, so a failure here is
    about this repository's own public references rather than the wider web.

.PARAMETER Root
    Repository root. Defaults to the parent of scripts/ci.

.PARAMETER Online
    Verify repository-owned URLs over HTTPS in addition to the offline checks.

.EXAMPLE
    ./scripts/ci/check-links.ps1

.EXAMPLE
    ./scripts/ci/check-links.ps1 -Online
#>
param(
    [string]$Root,
    [switch]$Online
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
}

$Root = (Resolve-Path -LiteralPath $Root).Path
$expectedOwner = 'code-amalps'
$expectedRepo = 'Triagent'
$expectedSite = 'Triagent'

$readmeMarker = 'TODO' + '(readme)'
$staleSlug = 'code-amalps/' + 'TokenGate'
$staleSlugPattern = [regex]::Escape($staleSlug) + '(?![A-Za-z0-9_-])'

$errors = New-Object System.Collections.Generic.List[string]
$relativeCount = 0
$urlCount = 0

function Get-RepositoryFiles {
    param([string]$RepositoryRoot)

    $git = Get-Command git -ErrorAction SilentlyContinue
    $list = @()
    if ($null -ne $git -and (Test-Path -LiteralPath (Join-Path $RepositoryRoot '.git'))) {
        Push-Location $RepositoryRoot
        try {
            $tracked = & git ls-files
            if ($LASTEXITCODE -ne 0) {
                throw 'git ls-files failed.'
            }
        }
        finally {
            Pop-Location
        }

        $list = @($tracked)
    }
    else {
        $list = @(Get-ChildItem -LiteralPath $RepositoryRoot -Recurse -File | ForEach-Object {
            $_.FullName.Substring($RepositoryRoot.Length).TrimStart('\', '/').Replace('\', '/')
        })
    }

    return @($list | Where-Object {
        $path = $_
        if ($path -match '^(docs/plan|artifacts|site|node_modules)/') { return $false }
        if ($path -match '(^|/)(bin|obj|node_modules|\.git)/') { return $false }
        if ($path -match 'package-lock\.json$') { return $false }
        if ($path -match '^docs/benchmark/(bench-requests\.csv|raw/)') { return $false }
        if ($path -eq 'README') { return $true }
        return $path -match '\.(md|markdown|yml|yaml|json|ps1|csproj|html|txt)$'
    })
}

function Get-LineNumber {
    param([string]$Text, [int]$Index)

    if ($Index -lt 0) { return 0 }
    $line = 1
    for ($i = 0; $i -lt $Index -and $i -lt $Text.Length; $i++) {
        if ($Text[$i] -eq "`n") { $line++ }
    }

    return $line
}

function Test-RelativeTarget {
    param(
        [string]$FilePath,
        [string]$Target,
        [string]$Text
    )

    if ($Target.StartsWith('<') -and $Target.EndsWith('>')) {
        $Target = $Target.Substring(1, $Target.Length - 2)
    }

    $Target = $Target.Trim()
    if ([string]::IsNullOrWhiteSpace($Target)) { return }
    if ($Target.StartsWith('#')) { return }
    if ($Target -match '^(https?|mailto|tel|data):') { return }
    if ($Target -match '\{\{|\$\{') { return }

    $clean = ($Target -split '#', 2)[0]
    $clean = ($clean -split '\?', 2)[0]
    if ([string]::IsNullOrWhiteSpace($clean)) { return }

    try {
        $clean = [Uri]::UnescapeDataString($clean)
    }
    catch {
        # Keep the raw value and let the existence check report it.
    }

    $full = if ($clean.StartsWith('/')) {
        Join-Path $Root $clean.TrimStart('/')
    }
    else {
        Join-Path (Split-Path -Parent $FilePath) $clean
    }

    $script:relativeCount++
    $exists = $false
    try {
        $exists = Test-Path -LiteralPath $full
    }
    catch {
        $exists = $false
    }

    if (-not $exists) {
        $line = Get-LineNumber -Text $Text -Index ($Text.IndexOf($Target, [StringComparison]::Ordinal))
        $relative = $FilePath.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/')
        $errors.Add("${relative}:${line}: relative link '$Target' does not resolve.")
    }
}

$files = Get-RepositoryFiles -RepositoryRoot $Root
$repositoryUrls = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)

foreach ($relativePath in $files) {
    $fullPath = Join-Path $Root ($relativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $fullPath)) { continue }
    $text = [IO.File]::ReadAllText($fullPath, [Text.Encoding]::UTF8)
    $display = $relativePath

    if ($text.IndexOf($readmeMarker, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        $index = $text.IndexOf($readmeMarker, [StringComparison]::OrdinalIgnoreCase)
        $line = Get-LineNumber -Text $text -Index $index
        $errors.Add("${display}:${line}: unresolved README placeholder marker.")
    }

    $staleMatch = [regex]::Match(
        $text,
        $staleSlugPattern,
        [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if ($staleMatch.Success) {
        $line = Get-LineNumber -Text $text -Index $staleMatch.Index
        $errors.Add("${display}:${line}: references the non-existent TokenGate repository slug; use ${expectedOwner}/${expectedRepo}.")
    }

    # URLs are checked across the whole file, including code blocks and badges.
    foreach ($match in [regex]::Matches($text, 'https?://[^\s<>"''`\)\]\}]+')) {
        $url = $match.Value.TrimEnd('.', ',', ';', ':')
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        $urlCount++
        if ($url -match '^(https?)://(www\.)?github\.com/([^/]+)/([^/#?]+)') {
            $owner = $Matches[3]
            $repo = $Matches[4]
            if ($repo.EndsWith('.git')) { $repo = $repo.Substring(0, $repo.Length - 4) }
            if ($owner -ieq $expectedOwner) {
                if ($repo -ine $expectedRepo) {
                    $line = Get-LineNumber -Text $text -Index $match.Index
                    $errors.Add("${display}:${line}: GitHub link '$url' must use ${expectedOwner}/${expectedRepo}.")
                }
                else {
                    [void]$repositoryUrls.Add($url)
                    if ($url -match '^https?://(www\.)?github\.com/[^/]+/[^/]+/blob/(development|main)/([^#?]+)') {
                        $linked = $Matches[3]
                        $linkedPath = Join-Path $Root ($linked.Replace('/', [IO.Path]::DirectorySeparatorChar))
                        if (-not (Test-Path -LiteralPath $linkedPath)) {
                            $line = Get-LineNumber -Text $text -Index $match.Index
                            $errors.Add("${display}:${line}: repository link '$url' points at a missing file.")
                        }
                    }
                }
            }
        }
        elseif ($url -match '^https?://code-amalps\.github\.io/([^/#?]+)') {
            if ($Matches[1] -ine $expectedSite) {
                $line = Get-LineNumber -Text $text -Index $match.Index
                $errors.Add("${display}:${line}: Pages link '$url' must be under code-amalps.github.io/${expectedSite}/.")
            }
            else {
                [void]$repositoryUrls.Add($url)
            }
        }
        elseif ($url -match '^https?://raw\.githubusercontent\.com/code-amalps/([^/]+)') {
            if ($Matches[1] -ine $expectedRepo) {
                $line = Get-LineNumber -Text $text -Index $match.Index
                $errors.Add("${display}:${line}: raw link '$url' must use ${expectedOwner}/${expectedRepo}.")
            }
        }
        elseif ($url -match '^https?://ghcr\.io/code-amalps/([^:/?#]+)') {
            $package = $Matches[1]
            if ($package -notin @('tokengate-api', 'tokengate-ui')) {
                $line = Get-LineNumber -Text $text -Index $match.Index
                $errors.Add("${display}:${line}: GHCR link '$url' uses an unexpected package name.")
            }
        }
    }

    # Relative links are checked in Markdown outside fenced code blocks.
    if ($relativePath -match '\.(md|markdown)$' -or $relativePath -eq 'README') {
        $withoutFences = [regex]::Replace($text, '(?ms)^\s*(```|~~~).*?^\s*\1\s*$', '')
        $linkPatterns = @(
            '!?\[[^\]]*\]\((?<target><[^>]+>|[^)\s]+)(?:\s+"[^"]*")?\)',
            '(?m)^\s*\[[^\]]+\]:\s*(?<target>\S+)'
        )
        foreach ($pattern in $linkPatterns) {
            foreach ($match in [regex]::Matches($withoutFences, $pattern)) {
                $target = $match.Groups['target'].Value
                Test-RelativeTarget -FilePath $fullPath -Target $target -Text $withoutFences
            }
        }
    }
}

if ($Online) {
    $unique = @($repositoryUrls | Sort-Object)
    Write-Host "Checking $($unique.Count) repository-owned URLs online ..."
    foreach ($url in $unique) {
        $response = $null
        $lastError = $null
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            try {
                $response = Invoke-WebRequest -UseBasicParsing -Uri $url -Method Head -MaximumRedirection 5 -TimeoutSec 30 -Headers @{
                    'User-Agent' = 'TokenGate-link-check'
                }
                if ($response.StatusCode -eq 405 -or $response.StatusCode -eq 403) {
                    $response = Invoke-WebRequest -UseBasicParsing -Uri $url -Method Get -MaximumRedirection 5 -TimeoutSec 30 -Headers @{
                        'User-Agent' = 'TokenGate-link-check'
                    }
                }

                if ($response.StatusCode -lt 400) { break }
                $lastError = "HTTP $($response.StatusCode)"
            }
            catch {
                $lastError = $_.Exception.Message
                if ($attempt -lt 3) { Start-Sleep -Seconds 2 }
            }
        }

        if ($null -eq $response -or $response.StatusCode -ge 400) {
            $errors.Add("online: '$url' did not resolve ($lastError).")
        }
    }
}

$fileCount = @($files).Count
if ($errors.Count -gt 0) {
    Write-Host "Link check failed: $($errors.Count) problem(s) across $fileCount files."
    foreach ($errorMessage in $errors) {
        Write-Host "  - $errorMessage"
    }

    exit 1
}

$onlineSummary = if ($Online) { ", $($repositoryUrls.Count) repository URLs online" } else { '' }
Write-Host "Link check passed: $fileCount files, $relativeCount relative links, $urlCount URLs$onlineSummary."
exit 0
