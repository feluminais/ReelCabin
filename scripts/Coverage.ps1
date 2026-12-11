#Requires -Version 7.6

<#
.SYNOPSIS
  Runs the .NET tests with code coverage and writes a summary plus an HTML report to coverage-report/. Fails when
  ReelCabin.Core or ReelCabin.Server is under the line coverage floor (scripts/Test-CoverageFloor.ps1).
.NOTES
  The tests run through scripts/Test.ps1, with its priority, caps and one-run-at-a-time lock.
  Needs the local tools: dotnet tool restore
#>
param(
    # Release avoids the file locks a running Debug ReelCabin.exe puts on the Debug output.
    [string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $results = Join-Path $root 'TestResults'
    $report = Join-Path $root 'coverage-report'
    Remove-Item $results, $report -Recurse -Force -ErrorAction SilentlyContinue

    $env:ReelCabinNoShortcut = 'true'
    dotnet tool restore | Out-Null
    & (Join-Path $PSScriptRoot 'Test.ps1') -Suite core, desktop, server -Coverage -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "The tests failed ($LASTEXITCODE)" }

    dotnet reportgenerator "-reports:$results\**\*.cobertura.xml" "-targetdir:$report" '-assemblyfilters:+ReelCabin.*;-*.Tests' '-reporttypes:TextSummary;Html'
    Get-Content (Join-Path $report 'Summary.txt')
    Write-Host "HTML report: $report\index.html"

    # The floor the weekly coverage workflow holds Core and Server to.
    & (Join-Path $PSScriptRoot 'Test-CoverageFloor.ps1') -Results $results
    if ($LASTEXITCODE -ne 0) { throw 'Line coverage is under the floor.' }
}
finally {
    Pop-Location
}
