<#
.SYNOPSIS
  Verifies that backlog stories, status checkboxes, progress entries, and gate evidence agree.
.PARAMETER BacklogPath
  Backlog Markdown path. Defaults to docs/13-BACKLOG.md in this repository.
.PARAMETER StatusPath
  Status Markdown path. Defaults to STATUS.md in this repository.
.PARAMETER ProgressLogPath
  Progress log path. Defaults to PROGRESS_LOG.md in this repository.
#>
[CmdletBinding()]
param(
    [string]$BacklogPath,
    [string]$StatusPath,
    [string]$ProgressLogPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $BacklogPath) { $BacklogPath = Join-Path $repoRoot 'docs/13-BACKLOG.md' }
if (-not $StatusPath) { $StatusPath = Join-Path $repoRoot 'STATUS.md' }
if (-not $ProgressLogPath) { $ProgressLogPath = Join-Path $repoRoot 'PROGRESS_LOG.md' }

foreach ($path in @($BacklogPath, $StatusPath, $ProgressLogPath)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Write-Host "FAIL Required tracker file is missing: $path" -ForegroundColor Red
        exit 1
    }
}

$backlogText = Get-Content -LiteralPath $BacklogPath -Raw
$statusText = Get-Content -LiteralPath $StatusPath -Raw
$logText = Get-Content -LiteralPath $ProgressLogPath -Raw
$errors = [System.Collections.Generic.List[string]]::new()

$backlogIds = [regex]::Matches($backlogText, '(?m)^###\s+(M\d+-S\d+)\s+—') |
    ForEach-Object { $_.Groups[1].Value }
$statusRows = [regex]::Matches($statusText, '(?m)^-\s+\[([ xX])\]\s+(M\d+-S\d+)\b')
$statusIds = @($statusRows | ForEach-Object { $_.Groups[2].Value })

if ($backlogIds.Count -eq 0) { $errors.Add('No story IDs were found in the backlog.') }
if ($backlogIds.Count -ne @($backlogIds | Select-Object -Unique).Count) {
    $errors.Add('The backlog contains duplicate story IDs.')
}
if ($statusIds.Count -ne @($statusIds | Select-Object -Unique).Count) {
    $errors.Add('STATUS.md contains duplicate story IDs.')
}

$missingFromStatus = @($backlogIds | Where-Object { $_ -notin $statusIds })
$missingFromBacklog = @($statusIds | Where-Object { $_ -notin $backlogIds })
if ($missingFromStatus.Count -gt 0) { $errors.Add("Stories missing from STATUS.md: $($missingFromStatus -join ', ')") }
if ($missingFromBacklog.Count -gt 0) { $errors.Add("Stories missing from backlog: $($missingFromBacklog -join ', ')") }

$loggedStoryIds = [regex]::Matches($logText, '(?m)^- Stories:\s*(.+)$') |
    ForEach-Object { [regex]::Matches($_.Groups[1].Value, '\bM\d+-S\d+\b') } |
    ForEach-Object { $_.Value }
foreach ($row in $statusRows) {
    if ($row.Groups[1].Value -match '[xX]') {
        $storyId = $row.Groups[2].Value
        if ($storyId -notin $loggedStoryIds) { $errors.Add("Checked story $storyId has no entry in PROGRESS_LOG.md.") }
    }
}

foreach ($line in ($statusText -split "`r?`n")) {
    if ($line -match '^\|\s*(G\d+)\s*\|') {
        $cells = @($line.Trim().Trim('|').Split('|') | ForEach-Object { $_.Trim() })
        if ($cells.Count -ge 4 -and $cells[2] -eq 'VERIFIED') {
            $evidenceCell = $cells[3]
            if ($evidenceCell -notmatch '\]\(evidence/G\d+/[^)]+\)') {
                $errors.Add("Gate $($cells[0]) is VERIFIED without a Markdown link to evidence/G<n>/.")
            }
            elseif ($evidenceCell -notmatch "\]\(evidence/$($cells[0])/") {
                $errors.Add("Gate $($cells[0]) evidence link must point to its own evidence folder.")
            }
        }
    }
}

if ($errors.Count -gt 0) {
    foreach ($message in $errors) { Write-Host "FAIL $message" -ForegroundColor Red }
    exit 1
}

Write-Host "Tracker check passed: $($backlogIds.Count) stories match; checked stories are logged; verified gates link to evidence."
