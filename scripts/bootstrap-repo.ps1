<#
.SYNOPSIS
  Initialises this folder as the Triagent git repository, commits the plan pack,
  creates the GitHub repo (if the GitHub CLI is available) and pushes.

.EXAMPLE
  ./scripts/bootstrap-repo.ps1 -Owner your-github-username
  ./scripts/bootstrap-repo.ps1 -Owner your-org -RepoName triagent -Visibility private

.NOTES
  Written for PowerShell 7+ on Windows. Not executed during plan-pack creation
  (no PowerShell in the authoring environment) - review before first use.
  Starts PRIVATE on purpose; make the repo public only after the M7 secret scan.
#>
param(
    [Parameter(Mandatory = $true)][string]$Owner,
    [string]$RepoName = "triagent",
    [ValidateSet("private", "public")][string]$Visibility = "private"
)

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Set-Location $repoRoot

function Test-Tool([string]$name) {
    return [bool](Get-Command $name -ErrorAction SilentlyContinue)
}

if (-not (Test-Tool "git")) {
    Write-Error "git was not found on PATH. Install Git for Windows and re-run."
    exit 1
}

if (-not (Test-Path ".git")) {
    git init -b main
    if ($LASTEXITCODE -ne 0) { Write-Error "git init failed."; exit 1 }
}

$userName = git config user.name
$userEmail = git config user.email
if (-not $userName -or -not $userEmail) {
    Write-Error "Set your git identity first: git config --global user.name 'Your Name'; git config --global user.email 'you@example.com'"
    exit 1
}

git add -A
git diff --cached --quiet
if ($LASTEXITCODE -ne 0) {
    git commit -m "chore: add Triagent plan pack, tracking files and ADRs"
    if ($LASTEXITCODE -ne 0) { Write-Error "git commit failed."; exit 1 }
} else {
    Write-Host "Nothing new to commit."
}

$hasOrigin = $false
git remote get-url origin *> $null
if ($LASTEXITCODE -eq 0) { $hasOrigin = $true }

if ($hasOrigin) {
    Write-Host "Remote 'origin' already exists; pushing main."
    git push -u origin main
    exit $LASTEXITCODE
}

if (Test-Tool "gh") {
    gh auth status *> $null
    if ($LASTEXITCODE -ne 0) {
        Write-Error "GitHub CLI is not logged in. Run 'gh auth login' and re-run this script."
        exit 1
    }
    gh repo create "$Owner/$RepoName" "--$Visibility" --source . --remote origin --push
    if ($LASTEXITCODE -ne 0) { Write-Error "gh repo create failed (does the repo already exist?)."; exit 1 }
    Write-Host "Done: https://github.com/$Owner/$RepoName ($Visibility)"
} else {
    Write-Host ""
    Write-Host "GitHub CLI (gh) not found. Manual steps:"
    Write-Host "  1. Create an EMPTY $Visibility repository named '$RepoName' on GitHub (no README/licence)."
    Write-Host "  2. git remote add origin https://github.com/$Owner/$RepoName.git"
    Write-Host "  3. git push -u origin main"
}
