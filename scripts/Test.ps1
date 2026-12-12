#Requires -Version 7.6

<#
.SYNOPSIS
  Builds and tests ReelCabin on this PC without taking it over. Every local build and test run goes through here.
.DESCRIPTION
  Runs at BelowNormal priority with the thread and worker caps of HeavyJob.psm1 and holds the machine-wide mutex
  Global\ReelCabinHeavyJob, so a second run waits in line instead of doubling the load. It builds, then tests.
  The .NET suites run before Android, never beside it. The number of test applications at once and of tests at a time
  in each follow the cores this process may use (Get-TestRunShape).

  The Windows app and Coverage workflows run the .NET tests through this script too. On a GitHub runner it takes no
  lock, keeps normal priority and does not cap the build, but sizes the test run by the same rule.

  Exit code: 0 when everything passed, 1 when a test or the Android build failed, 2 when the .NET build failed.
.PARAMETER Suite
  core, desktop, server, android or all (the default). Several are given as core,server.
.PARAMETER Filter
  A test class or method: MediaFileRulesTests, MediaFileRulesTests.IsVideo_ChecksExtension, or a fully qualified name.
  On Android it runs only the unit tests that match, without detekt and lint, and compares their screenshots.
.PARAMETER Record
  Android: writes the screenshot baselines again (Roborazzi's record mode) instead of comparing against them, for every
  screenshot test or those -Filter matches. Review the changed PNGs before committing them.
.PARAMETER Coverage
  Collects .NET code coverage as Cobertura into TestResults/. The Android tests run without it.
.PARAMETER Trx
  Writes a TRX report with every .NET test's duration into TestResults/, one file a test project (xunit v3's
  --report-xunit-trx).
.PARAMETER Full
  Lifts the thread and worker caps for a run when the PC is free. The priority and the mutex stay, and the tests in
  flight still do not outnumber the cores.
.PARAMETER NoBuild
  Tests the .NET build that is already there.
.PARAMETER Configuration
  The .NET build configuration. Default: Debug.
.EXAMPLE
  scripts/Test.ps1
.EXAMPLE
  scripts/Test.ps1 -Suite core -Filter MediaFileRulesTests
.EXAMPLE
  scripts/Test.ps1 -Full -WhatIf
  Prints the commands a run would start, without starting them.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string[]]$Suite = @('all'),
    [string]$Filter,
    [switch]$Coverage,
    [switch]$Trx,
    [switch]$Full,
    [switch]$NoBuild,
    [switch]$Record,
    [string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'HeavyJob.psm1')

$projects = [ordered]@{
    core = 'tests/ReelCabin.Core.Tests/ReelCabin.Core.Tests.csproj'
    desktop = 'tests/ReelCabin.Desktop.Tests/ReelCabin.Desktop.Tests.csproj'
    server = 'tests/ReelCabin.Server.Tests/ReelCabin.Server.Tests.csproj'
}
# -File passes core,server as one string.
$names = @($Suite -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
foreach ($name in $names) {
    if ($name -notin @($projects.Keys) + 'android', 'all') { throw "Unknown suite '$name'. Use core, desktop, server, android or all." }
}
if ('all' -in $names) { $names = @($projects.Keys) + 'android' }
$dotnetSuites = @($projects.Keys | Where-Object { $_ -in $names })
$android = 'android' -in $names
if ($Record -and -not $android) { throw '-Record writes Android screenshot baselines. Add android to -Suite.' }

# xunit v3 query filters, any of which may match: /assembly/namespace/class/method.
function Get-FilterQueries([string]$Text) {
    $parts = $Text.Split('.')
    if ($parts.Count -eq 1) { return @("/*/*/$Text/*", "/*/*/*/$Text") }
    return @("/*/*/$($parts[-2])/$($parts[-1])", "/*/$($parts[0..($parts.Count - 2)] -join '.')/$($parts[-1])/*")
}

# A .NET test run still going after this long is stopped, so a hung test does not hold the run lock with every other
# run waiting behind it. A healthy run takes 3 minutes at most, about 9 on a loaded PC and more with coverage. The
# LanHost test serves for up to 15 minutes when REELCABIN_E2E_DIR is left set in the shell.
$timeLimit = [timespan]::FromMinutes(20)
$timedOut = 124

# Prints the command, runs it and returns its exit code. Gradle's output is also kept in $script:output.
# With -Limit, a run past it is ended with everything it started and returns $timedOut. Microsoft.Testing.Platform's
# own --timeout only cancels the session: a test blocked on a thread or a lock keeps the test application running.
function Invoke-Step([string]$Command, [string[]]$Arguments, [timespan]$Limit = [timespan]::Zero) {
    Write-Host "$(Get-Date -Format 'HH:mm:ss') > $Command $($Arguments -join ' ')"
    if ($WhatIfPreference) { return 0 }
    if ($Command -eq '.\gradlew.bat') {
        $result = Invoke-Gradle $Arguments
        $script:output = $result.Output
        return $result.Code
    }
    if ($Limit -eq [timespan]::Zero) {
        & $Command @Arguments | Out-Host
        return $LASTEXITCODE
    }
    $start = [Diagnostics.ProcessStartInfo]::new($Command)
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    # The process starts in .NET's current directory, which Push-Location does not move.
    $start.WorkingDirectory = (Get-Location).Path
    $process = [Diagnostics.Process]::Start($start)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try {
        # Short waits, so a stopped script (Ctrl+C, a stopped pipeline) gets out of the loop.
        while (-not $process.WaitForExit(500)) {
            if ($clock.Elapsed -lt $Limit) { continue }
            $running = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)" |
                    Where-Object Name -like 'ReelCabin.*.Tests.exe' | ForEach-Object { $_.Name -replace '\.exe$', '' })
            $process.Kill($true)
            $process.WaitForExit()
            $still = if ($running) { $running -join ', ' } else { 'no test application' }
            Write-Host ("$(Get-Date -Format 'HH:mm:ss') Stopped at the time limit of $($Limit.TotalMinutes) minutes. " +
                "Still running: $still.")
            return $timedOut
        }
        # The wait without a time lets the output the process wrote last reach the console.
        $process.WaitForExit()
        return $process.ExitCode
    }
    finally {
        # Any other way out, a stopped script among them, must not leave tests running beside the next holder of the
        # run lock.
        if (-not $process.HasExited) {
            $process.Kill($true)
            $process.WaitForExit()
        }
        $process.Dispose()
    }
}

function Add-TestFailure([string]$Name, [int]$Code) {
    $failed.Add($(if ($Code -eq $timedOut) { "$Name (time limit)" } else { $Name }))
}

$failed = [Collections.Generic.List[string]]::new()
$buildFailed = $false
$started = Get-Date
Push-Location $root
try {
    # Inside the try, so a wait stopped with Ctrl+C still reaches Exit-HeavyJob.
    if (-not $WhatIfPreference) { Enter-HeavyJob "scripts/Test.ps1 -Suite $($names -join ',') in $root" }
    if ($dotnetSuites.Count -gt 0 -and -not $NoBuild) {
        $all = $dotnetSuites.Count -eq $projects.Count
        $targets = if ($all) { @('ReelCabin.sln') } else { @($dotnetSuites | ForEach-Object { $projects[$_] }) }
        foreach ($target in $targets) {
            $code = Invoke-Step 'dotnet' (@('build', $target, '--configuration', $Configuration, '--nologo', '-v', 'quiet') +
                (Get-DotnetBuildCaps -Full:$Full))
            if ($code -ne 0) {
                Write-Host "The .NET build failed (exit $code)."
                $buildFailed = $true
                break
            }
        }
    }

    if ($dotnetSuites.Count -gt 0 -and -not $buildFailed) {
        # Core and Server run their test collections in parallel. The Desktop project turns that off for itself
        # (TestAppBuilder.cs), so no --parallel switch here: one would override it.
        $shape = Get-TestRunShape -Full:$Full
        Write-Host ("$(Get-Date -Format 'HH:mm:ss') $($shape.Cores) cores: up to $($shape.Modules) test " +
            "application(s) at once, $($shape.Threads) test(s) at a time in each.")
        $platform = @('--max-threads', "$($shape.Threads)")
        if ($Coverage) { $platform += '--coverage', '--coverage-output-format', 'cobertura' }
        if ($Trx) { $platform += '--report-xunit-trx' }
        if ($Coverage -or $Trx) { $platform += '--results-directory', (Join-Path $root 'TestResults') }

        if ($Filter) {
            # One project at a time: a project without a match exits with 8, which is fine while another one matches.
            $matched = $false
            foreach ($s in $dotnetSuites) {
                $code = Invoke-Step 'dotnet' (@('test', '--project', $projects[$s], '--configuration', $Configuration, '--no-build', '--') +
                    $platform + '--filter-query' + (Get-FilterQueries $Filter)) $timeLimit
                if ($code -eq 0) { $matched = $true }
                elseif ($code -ne 8) { Add-TestFailure $s $code }
            }
            if (-not $matched -and -not $android -and $failed.Count -eq 0 -and -not $WhatIfPreference) {
                Write-Host "No .NET test matches '$Filter'."
                $failed.Add('filter')
            }
        }
        elseif ($dotnetSuites.Count -eq $projects.Count) {
            $modules = @('--max-parallel-test-modules', "$($shape.Modules)")
            $code = Invoke-Step 'dotnet' (@('test', '--solution', 'ReelCabin.sln', '--configuration', $Configuration, '--no-build') +
                $modules + '--' + $platform) $timeLimit
            if ($code -ne 0) { Add-TestFailure '.NET' $code }
        }
        else {
            foreach ($s in $dotnetSuites) {
                $code = Invoke-Step 'dotnet' (@('test', '--project', $projects[$s], '--configuration', $Configuration, '--no-build', '--') +
                    $platform) $timeLimit
                if ($code -ne 0) { Add-TestFailure $s $code }
            }
        }
    }

    if ($android -and -not $buildFailed) {
        if ($Coverage) { Write-Host 'The Android tests run without coverage.' }
        Push-Location (Join-Path $root 'android')
        try {
            $gradle = @('--console=plain') + (Get-GradleCaps -Full:$Full)
            if ($Record) {
                # --rerun: Gradle would otherwise take the results of an earlier run from its cache and record nothing.
                $tests = if ($Filter) { @('--tests', "*$Filter") } else { @() }
                $code = Invoke-Step '.\gradlew.bat' ($gradle + ':app:testDebugUnitTest' + $tests + '--rerun' + '-Proborazzi.test.record=true')
                if ($code -ne 0) { $failed.Add('android') }
            }
            elseif ($Filter) {
                # --rerun: a test asked for by name runs, even when Gradle has its result from an earlier run.
                $code = Invoke-Step '.\gradlew.bat' ($gradle + ':app:testDebugUnitTest' + '--tests' + "*$Filter" + '--rerun' +
                    '-Proborazzi.test.verify=true')
                # Next to the .NET suites, a filter that matches only there is fine.
                $noMatch = $code -ne 0 -and $script:output -match 'No tests found for given includes'
                if ($noMatch -and $dotnetSuites.Count -gt 0 -and $matched) { $code = 0 }
                if ($code -ne 0) { $failed.Add('android') }
            }
            else {
                $code = Invoke-Step '.\gradlew.bat' ($gradle + ':app:assembleDebug')
                if ($code -ne 0) { $failed.Add('android build') }
                else {
                    # Detekt, Android lint and the unit tests.
                    $code = Invoke-Step '.\gradlew.bat' ($gradle + 'qualityCheck')
                    if ($code -ne 0) { $failed.Add('android') }
                }
            }
        }
        finally {
            Pop-Location
        }
    }
}
finally {
    Pop-Location
    if (-not $WhatIfPreference) { Exit-HeavyJob }
}

if ($WhatIfPreference) { exit 0 }
$took = '{0:mm\:ss}' -f ((Get-Date) - $started)
if ($buildFailed) { Write-Host "$(Get-Date -Format 'HH:mm:ss') Build failed after $took."; exit 2 }
if ($failed.Count -gt 0) { Write-Host "$(Get-Date -Format 'HH:mm:ss') Failed after ${took}: $($failed -join ', ')."; exit 1 }
Write-Host "$(Get-Date -Format 'HH:mm:ss') Passed in $took."
exit 0
