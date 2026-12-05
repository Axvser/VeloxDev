param(
    [switch]$Apply,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$python = if (Get-Command python3.11 -ErrorAction SilentlyContinue) { 'python3.11' } else { 'python' }

$tempStatus = & $python (Join-Path $PSScriptRoot 'coord.py') temp check
if ($LASTEXITCODE -ne 0) {
    Write-Error "registered temp directories are not all gitignored"
    exit 1
}

$trackedBuild = @(git -C $root ls-files | Where-Object {
    $_ -match '(^|/)(bin|obj|TestResults)/' -or
    $_ -match '\.(dll|pdb|exe|nupkg|snupkg|trx)$'
})
if ($trackedBuild.Count -gt 0) {
    Write-Error "tracked build artifacts: $($trackedBuild.Count)"
    exit 1
}

$empty = @(Get-ChildItem $root -Directory -Recurse -Force |
    Where-Object { $_.FullName -notmatch '[\\/]\.git([\\/]|$)' -and @(Get-ChildItem $_.FullName -Force).Count -eq 0 })
Write-Host "workspace check passed; registered temp dirs:"
$tempStatus | ForEach-Object { Write-Host "  $_" }
Write-Host "empty directories: $($empty.Count)"

if (-not $Apply) { return }

& $python (Join-Path $PSScriptRoot 'coord.py') temp clean --all
foreach ($dir in ($empty | Sort-Object { $_.FullName.Length } -Descending)) {
    if (Test-Path $dir.FullName) { Remove-Item $dir.FullName -Force -ErrorAction SilentlyContinue }
}
Write-Host "cleaned registered temp dirs and empty directories"
