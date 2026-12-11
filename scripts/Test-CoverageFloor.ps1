#Requires -Version 7.6

<#
.SYNOPSIS
  Fails when the line coverage of ReelCabin.Core or ReelCabin.Server is under the floor.
.DESCRIPTION
  Reads the Cobertura files that a run with coverage wrote to TestResults/ (scripts/Coverage.ps1 locally, the weekly
  coverage workflow in CI). Each test project writes its own report, and an assembly shows up in every report of a
  project that loads it. A line counts as covered when any report covers it, so the reports are merged line by line
  before the rate is worked out. Desktop has no floor.

  Exit code: 0 when every assembly is at or over the floor, 1 when one is under it or missing from the reports.
.PARAMETER Floor
  The lowest line coverage that passes, in percent. Default: 85.
.PARAMETER Assembly
  The assemblies held to the floor. Default: ReelCabin.Core and ReelCabin.Server.
.PARAMETER Results
  The folder with the *.cobertura.xml files. Default: TestResults/ in the repository.
.EXAMPLE
  scripts/Test-CoverageFloor.ps1 -Floor 90
#>
param(
    [double]$Floor = 85,
    [string[]]$Assembly = @('ReelCabin.Core', 'ReelCabin.Server'),
    [string]$Results = (Join-Path (Split-Path -Parent $PSScriptRoot) 'TestResults')
)
$ErrorActionPreference = 'Stop'

$files = @(Get-ChildItem $Results -Filter '*.cobertura.xml' -Recurse -ErrorAction SilentlyContinue)
if ($files.Count -eq 0) {
    Write-Host "No Cobertura files in $Results. Run scripts/Coverage.ps1 first."
    exit 1
}

# Per assembly: every line any report lists, and those that any report saw run. A line is file path plus number.
$lines = @{}
$covered = @{}
foreach ($name in $Assembly) {
    $lines[$name] = [Collections.Generic.HashSet[string]]::new()
    $covered[$name] = [Collections.Generic.HashSet[string]]::new()
}
foreach ($file in $files) {
    $xml = [xml](Get-Content $file.FullName -Raw)
    foreach ($package in $xml.coverage.packages.package) {
        if (-not $lines.ContainsKey($package.name)) { continue }
        # Only the class's own <lines>: the ones under <methods> repeat them.
        foreach ($line in $package.SelectNodes('classes/class/lines/line')) {
            $key = "$($line.ParentNode.ParentNode.filename):$($line.number)"
            $null = $lines[$package.name].Add($key)
            if ([long]$line.hits -gt 0) { $null = $covered[$package.name].Add($key) }
        }
    }
}

$under = @()
Write-Host "Line coverage from $($files.Count) reports, floor $Floor%:"
foreach ($name in $Assembly) {
    $total = $lines[$name].Count
    if ($total -eq 0) {
        Write-Host "  ${name}: not in any report"
        $under += $name
        continue
    }
    $rate = 100.0 * $covered[$name].Count / $total
    Write-Host ([string]::Format([cultureinfo]::InvariantCulture, '  {0}: {1:0.00}% ({2} of {3} lines)',
            $name, $rate, $covered[$name].Count, $total))
    if ($rate -lt $Floor) { $under += $name }
}
if ($under.Count -gt 0) {
    Write-Host "Under the $Floor% floor: $($under -join ', ')."
    exit 1
}
exit 0
