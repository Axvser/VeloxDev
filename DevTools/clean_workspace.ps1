param(
    [switch]$Apply,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$allowedRootDots = @('.git', '.github', '.vscode', '.claude', '.scratch', '.veloxdev', '.vs')
$errors = [System.Collections.Generic.List[string]]::new()

Get-ChildItem $root -Directory -Force |
    Where-Object { $_.Name.StartsWith('.') -and $_.Name -notin $allowedRootDots } |
    ForEach-Object { $errors.Add("unapproved root temp directory: $($_.Name)") }

$trackedBuild = @(git -C $root ls-files | Where-Object { $_ -match '(^|/)(bin|obj|TestResults|artifacts|packages)/' -or $_ -match '\.(dll|pdb|exe|nupkg|trx)$' })
if ($trackedBuild.Count -gt 0) { $errors.Add("tracked build artifacts: $($trackedBuild.Count)") }

$empty = @(Get-ChildItem $root -Directory -Recurse -Force |
    Where-Object { $_.FullName -notmatch '[\/]\.git([\/]|$)' -and @(Get-ChildItem $_.FullName -Force).Count -eq 0 })

if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Error $_ }
    exit 1
}

Write-Host "workspace check passed; empty directories: $($empty.Count)"
if (-not $Apply) { return }
foreach ($dir in ($empty | Sort-Object { $_.FullName.Length } -Descending)) {
    if (Test-Path $dir.FullName) { Remove-Item $dir.FullName -Force -ErrorAction SilentlyContinue }
}
Write-Host "removed $($empty.Count) empty directories"
