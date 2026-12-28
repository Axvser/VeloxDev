#!/usr/bin/env pwsh
# Runs every headless adapter suite by path. They are also registered under /Test/Functional/Headless/
# in VeloxDev.slnx; this script is the fast loop that skips the rest of the solution.
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path

$projects = @(
    Join-Path $root 'VeloxDev.WPF.Headless.Tests/VeloxDev.WPF.Headless.Tests.csproj'
    Join-Path $root 'VeloxDev.Avalonia.Headless.Tests/VeloxDev.Avalonia.Headless.Tests.csproj'
    Join-Path $root 'VeloxDev.WinForms.Headless.Tests/VeloxDev.WinForms.Headless.Tests.csproj'
    Join-Path $root 'VeloxDev.Razor.Headless.Tests/VeloxDev.Razor.Headless.Tests.csproj'
    Join-Path $root 'VeloxDev.Jalium.Headless.Tests/VeloxDev.Jalium.Headless.Tests.csproj'
)

$failed = @()

foreach ($project in $projects)
{
    Write-Host "==> $project"
    # 结果目录放在工程自身的 bin 下：受限令牌的测试进程写不进 %TEMP% 的 TestResults。
    dotnet test $project --nologo -v minimal --results-directory (Join-Path (Split-Path -Parent $project) 'bin/TestResults')
    if ($LASTEXITCODE -ne 0)
    {
        $failed += $project
    }
}

if ($failed.Count -gt 0)
{
    Write-Error "headless adapter tests failed: $($failed -join ', ')"
    exit 1
}

Write-Host 'all headless adapter tests passed'
