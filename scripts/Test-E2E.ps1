#Requires -Version 7.6

<#
.SYNOPSIS
  Runs the end-to-end tests: the Android app's download queue and watch-together seat against the real sharing server.
.DESCRIPTION
  Not part of a normal test run. The network is 127.0.0.1: the sharing server listens there over TLS with its own
  certificate, one film on disk and one signed-in phone account, so nothing reaches the home network and Windows
  Firewall has nothing to ask about. The PC side runs as the LanHost test in ReelCabin.Server.Tests, which also sits
  a desktop seat in any room the phone opens; the phone side runs as LanE2ETest in the Android unit tests, on the JVM.

  The script builds the server tests, starts the host, waits for it to write server.json, runs the phone tests, then
  stops the host. It prints where the Gradle report is. The host's run folder in %TEMP% is deleted after a pass and
  kept after a failure, with its path printed: host.log and desktop.log are there. It runs with the priority, caps
  and one-run-at-a-time lock of scripts/Test.ps1 (HeavyJob.psm1).
.PARAMETER Configuration
  The .NET build configuration. Default: Debug.
.EXAMPLE
  scripts/Test-E2E.ps1
#>
param([string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path ([IO.Path]::GetTempPath()) "reelcabin-e2e-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $dir | Out-Null
Import-Module (Join-Path $PSScriptRoot 'HeavyJob.psm1')
$passed = $false
# Inside the try: a variable left set makes a later scripts/Test.ps1 in this shell run the LanHost test.
try {
    $env:REELCABIN_E2E_DIR = $dir
    Enter-HeavyJob "scripts/Test-E2E.ps1 in $root"
    $project = Join-Path $root 'tests\ReelCabin.Server.Tests'
    dotnet build $project --configuration $Configuration --nologo -v quiet @(Get-DotnetBuildCaps)
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
    $exe = Get-ChildItem (Join-Path $project "bin\$Configuration") -Filter 'ReelCabin.Server.Tests.exe' -Recurse |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $exe) { throw "ReelCabin.Server.Tests.exe was not built under $project\bin\$Configuration" }

    $hostLog = Join-Path $dir 'host.log'
    $server = Start-Process $exe.FullName -ArgumentList '-method', '*.LanHost.ServeUntilStopped' -NoNewWindow -PassThru `
        -RedirectStandardOutput $hostLog -RedirectStandardError (Join-Path $dir 'host.err.log')
    try {
        $ready = Join-Path $dir 'server.json'
        $until = (Get-Date).AddSeconds(60)
        while (-not (Test-Path $ready)) {
            if ($server.HasExited) { Get-Content $hostLog; throw 'The sharing server stopped before it was ready.' }
            if ((Get-Date) -gt $until) { throw 'The sharing server was not ready within 60 seconds.' }
            Start-Sleep -Milliseconds 200
        }

        Push-Location (Join-Path $root 'android')
        try {
            $gradle = Invoke-Gradle (@(Get-GradleCaps) + ':app:testDebugUnitTest' + '--tests' +
                'io.github.feluminais.reelcabin.e2e.*' + '--rerun' + '--console=plain')
            $passed = $gradle.Code -eq 0
        }
        finally {
            Pop-Location
        }
    }
    finally {
        New-Item -ItemType File (Join-Path $dir 'stop') -Force | Out-Null
        # Waits after a kill too: the host's logs stay open until it has gone, and the folder is deleted after a pass.
        if (-not $server.WaitForExit(15000)) { $server.Kill(); $server.WaitForExit() }
    }
}
finally {
    Remove-Item Env:REELCABIN_E2E_DIR -ErrorAction SilentlyContinue
    Exit-HeavyJob
    # Also after a build or start failure, which throws past the lines below.
    if (-not $passed) { Write-Host "Kept for a look: $dir" }
}

Write-Host "Phone test report: $(Join-Path $root 'android\app\build\reports\tests\testDebugUnitTest\index.html')"
if (-not $passed) { throw 'The end-to-end tests failed.' }
Remove-Item -LiteralPath $dir -Recurse -Force
