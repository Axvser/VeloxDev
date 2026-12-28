#!/usr/bin/env pwsh
# Line-coverage floors for Core and Extensions, measured from the two unit suites.
# Floors are ratchets: raise them when the measured value rises; never lower without a
# written reason in the PR.
#
# Measured 2026-12-21 (Debug, XPlat collector, 15.0, source-generated files excluded):
#   VeloxDev.Core merged from Core.Test + Extensions.Test: 81.8%
#   VeloxDev.Extensions.* (Agent + Execution):              79.9%
# Source-generated files under obj/ (*.g.cs) are compiler output, not authored lines; counting them
# let generated accessor volume swing the denominator by thousands of lines between builds.
# Floors sit about two points below the measured values to absorb per-OS coverage drift.
param(
    [double]$CoreFloor = 80.0,
    [double]$ExtensionFloor = 78.0,
    [switch]$NoGate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path ([System.IO.Path]::GetTempPath()) 'veloxdev-core-coverage'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue

function Get-LineHits([string]$File, [string]$Assembly)
{
    [xml]$document = Get-Content $File
    $package = $document.coverage.packages.package |
        Where-Object { $_.name -eq $Assembly } | Select-Object -First 1
    if (-not $package) { return @{} }

    $hits = @{}
    foreach ($class in $package.classes.class)
    {
        # Source-generated files (AIContextTree accessors, MVVM boilerplate) live under obj/ and are
        # compiler output, not authored lines; counting them volume-inflates the denominator.
        $file = [string]$class.filename
        if ($file -match '(^|[\\/])obj([\\/])' -or $file -like '*.g.cs') { continue }
        foreach ($line in $class.lines.line)
        {
            $key = '{0}|{1}' -f $class.name, $line.number
            $hits[$key] = ([int]$line.hits -gt 0)
        }
    }
    return $hits
}

function Find-Coverage([string]$Directory)
{
    $file = Get-ChildItem -Path $Directory -Recurse -Filter 'coverage.cobertura.xml' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $file) { throw "no coverage.cobertura.xml under $Directory" }
    return $file.FullName
}

function Merge-Hits([hashtable]$Target, [hashtable]$Source)
{
    foreach ($key in $Source.Keys) {
        $Target[$key] = ($Target[$key] -eq $true) -or ($Source[$key] -eq $true)
    }
    return $Target
}

$failed = @()
$coreHits = @{}
$extensionHits = @{}

$coreProject = Join-Path $root 'Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj'
$extensionProject = Join-Path $root 'Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/VeloxDev.Extensions.Test.csproj'
$coreResults = Join-Path $out 'core'
$extensionResults = Join-Path $out 'extension'

Write-Host '==> Core tests'
dotnet test $coreProject -c Debug --nologo "--collect:XPlat Code Coverage" --results-directory $coreResults
if ($LASTEXITCODE -ne 0) { $failed += 'Core tests failed' }
else {
    $coreFile = Find-Coverage $coreResults
    $coreHits = Get-LineHits $coreFile 'VeloxDev.Core'
}

Write-Host '==> Extensions tests'
dotnet test $extensionProject -c Debug --nologo "--collect:XPlat Code Coverage" --results-directory $extensionResults
if ($LASTEXITCODE -ne 0) { $failed += 'Extensions tests failed' }
else {
    $extensionFile = Find-Coverage $extensionResults
    $extensionHits = Merge-Hits (Get-LineHits $extensionFile 'VeloxDev.Extensions.Agent') (Get-LineHits $extensionFile 'VeloxDev.Extensions.Execution')
    $coreHits = Merge-Hits $coreHits (Get-LineHits $extensionFile 'VeloxDev.Core')
}

function Measure-Hits([hashtable]$Hits)
{
    $covered = @($Hits.Keys | Where-Object { $Hits[$_] -eq $true }).Count
    $total = $Hits.Count
    if ($total -eq 0) { return [pscustomobject]@{ Covered = 0; Lines = 0; Percent = 0.0 } }
    return [pscustomobject]@{
        Covered = $covered
        Lines = $total
        Percent = [math]::Round(100.0 * $covered / $total, 1)
    }
}

$core = Measure-Hits $coreHits
$extension = Measure-Hits $extensionHits

@(
    [pscustomobject]@{ Assembly = 'VeloxDev.Core'; Covered = $core.Covered; Lines = $core.Lines; Percent = $core.Percent; Floor = $CoreFloor }
    [pscustomobject]@{ Assembly = 'VeloxDev.Extensions.*'; Covered = $extension.Covered; Lines = $extension.Lines; Percent = $extension.Percent; Floor = $ExtensionFloor }
) | Format-Table -AutoSize | Out-String -Width 120 | Write-Host

if (-not $NoGate) {
    if ($core.Percent -lt $CoreFloor) { $failed += "Core: $($core.Percent)% < floor $CoreFloor%" }
    if ($extension.Percent -lt $ExtensionFloor) { $failed += "Extensions: $($extension.Percent)% < floor $ExtensionFloor%" }
}

if ($failed.Count -gt 0) {
    Write-Error ("core coverage gate failed:`n  " + ($failed -join "`n  "))
    exit 1
}

Write-Host 'core coverage gate passed'
