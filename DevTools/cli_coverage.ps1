#!/usr/bin/env pwsh
# CLI line-coverage floor. Runs the CLI test suite with the XPlat collector and
# reads the Cobertura root line-rate; the gate fails below the floor.
param(
    [double]$Floor = 60.0,
    [switch]$NoGate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Src/Test/Unit/Cli/VeloxDev.Cli.Test/VeloxDev.Cli.Test.csproj'
$results = Join-Path ([System.IO.Path]::GetTempPath()) 'veloxdev-cli-coverage'
Remove-Item $results -Recurse -Force -ErrorAction SilentlyContinue

Write-Host '==> CLI tests'
dotnet test $project -c Debug --nologo "--collect:XPlat Code Coverage" --results-directory $results
if ($LASTEXITCODE -ne 0) {
    Write-Error 'CLI tests failed'
    exit 1
}

$file = Get-ChildItem -Path $results -Recurse -Filter 'coverage.cobertura.xml' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $file) {
    Write-Error "no coverage.cobertura.xml under $results"
    exit 1
}

[xml]$coverage = Get-Content $file.FullName
$lineRate = $coverage.coverage.'line-rate'
if ([string]::IsNullOrEmpty($lineRate)) {
    $valid = [double]$coverage.coverage.'lines-valid'
    if ($valid -gt 0) { $lineRate = [double]$coverage.coverage.'lines-covered' / $valid }
}
if ([string]::IsNullOrEmpty($lineRate)) {
    Write-Error "coverage file has no line-rate: $($file.FullName)"
    exit 1
}

$percent = [math]::Round(100.0 * [double]$lineRate, 1)
Write-Host ("CLI line coverage: {0:N1}% (floor {1:N1}%)" -f $percent, $Floor)

if (-not $NoGate -and $percent -lt $Floor) {
    Write-Error "CLI coverage $percent% is below the $Floor% floor"
    exit 1
}

Write-Host 'CLI coverage gate passed'
