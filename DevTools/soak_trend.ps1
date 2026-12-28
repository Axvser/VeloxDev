#!/usr/bin/env pwsh
# Runs the industrial soak with periodic resource samples and writes a trend report.
# The test itself still enforces its own heap/thread budgets; this script adds the
# long-run trend artifact and a second, trend-level gate.
param(
    [int]$DurationSeconds = 1800,
    [int]$SampleSeconds = 10,
    [string]$OutputDirectory = (Join-Path $env:TEMP 'VeloxDev.Soak')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$samples = Join-Path $OutputDirectory 'soak-samples.csv'
Remove-Item $samples -Force -ErrorAction SilentlyContinue

$env:VELOXDEV_SOAK_SECONDS = $DurationSeconds.ToString([Globalization.CultureInfo]::InvariantCulture)
$env:VELOXDEV_SOAK_SAMPLE_SECONDS = $SampleSeconds.ToString([Globalization.CultureInfo]::InvariantCulture)
$env:VELOXDEV_SOAK_SAMPLES = $samples

Write-Host "==> soak ${DurationSeconds}s, sample every ${SampleSeconds}s"
dotnet run --project (Join-Path $root 'Src/Test/Performance/Industrial/VeloxDev.Industrial.Tests/VeloxDev.Industrial.Tests.csproj') `
    -c Debug -- --filter "TestCategory=Soak"
$testExit = $LASTEXITCODE

if (-not (Test-Path $samples)) {
    Write-Error "soak produced no samples at $samples"
    exit 1
}

$rows = @(Import-Csv $samples)
if ($rows.Count -eq 0) {
    Write-Error "soak sample file is empty: $samples"
    exit 1
}

$first = $rows[0]
$last = $rows[-1]
$firstHeap = [long]$first.heap_bytes
$lastHeap = [long]$last.heap_bytes
$retained = $lastHeap - $firstHeap
$gen2 = [int]$last.gen2 - [int]$first.gen2
$threads = [int]$last.threads - [int]$first.threads
$liveProbes = [int]$last.live_probes
$mid = $rows[[int][Math]::Floor($rows.Count / 2)]
$secondHalf = $lastHeap - [long]$mid.heap_bytes

$failures = @()
if ($testExit -ne 0) { $failures += "test exit $testExit" }
if ($retained -ge 96MB) { $failures += "retained $([math]::Round($retained / 1MB, 1)) MB (budget 96 MB)" }
if ($secondHalf -ge 16MB) { $failures += "second-half $([math]::Round($secondHalf / 1MB, 1)) MB (budget 16 MB)" }
if ([math]::Abs($threads) -gt 16) { $failures += "thread delta $threads (budget 16)" }
if ($liveProbes -gt 2) { $failures += "live probes $liveProbes (budget 2)" }

$md = Join-Path $OutputDirectory 'soak-trend.md'
@(
    '# Soak trend',
    '',
    "| | |",
    "|---|---:|",
    "| Duration | $($last.elapsed_seconds) s |",
    "| Cycles | $($last.cycles) |",
    "| Samples | $($rows.Count) |",
    "| Heap first / last | $([math]::Round($firstHeap / 1MB, 2)) / $([math]::Round($lastHeap / 1MB, 2)) MB |",
    "| Retained | $([math]::Round($retained / 1MB, 2)) MB |",
    "| Second-half growth | $([math]::Round($secondHalf / 1MB, 2)) MB |",
    "| Gen2 delta | $gen2 |",
    "| Thread delta | $threads |",
    "| Live probes (last) | $liveProbes |",
    '',
    $(if ($failures.Count -eq 0) { 'Result: **pass**' } else { 'Result: **FAIL** — ' + ($failures -join '; ') })
) | Set-Content $md -Encoding utf8

Write-Host "trend report: $md"
if ($failures.Count -gt 0) {
    Write-Error ("soak trend gate failed: " + ($failures -join '; '))
    exit 1
}
