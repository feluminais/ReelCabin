#Requires -Version 7.6

<#
.SYNOPSIS
  Starts the published desktop app and checks that it really runs: the smoke test of what ships.
.DESCRIPTION
  Every other test runs the code from a test host. This one runs the published folder, so a missing native library,
  a resource that was not copied or a crash on a real window fails here instead of on a user's PC.

  The app runs on a Windows desktop of its own (OwnDesktop.psm1), where nothing shows on screen or takes the focus,
  with a new data folder in %TEMP% that skips first run, never your own library or settings. It passes when:
    1. After 10 s it still runs, shows its main window and nothing else, and the window's thread answers.
    2. A screenshot of the main window is not blank (not one flat colour).
    3. Neither error.log in its data folder nor its own output holds an unhandled exception.
    4. Asked to close the way the title bar's close button does, it exits within 20 s with exit code 0.
    5. The libmpv beside it loads and has what the built-in player needs (libmpv\Test-Libmpv.ps1).

  On a pass the run folder is deleted. On a failure it is kept and printed: the screenshot, the app's output
  (output.log) and its data folder. Exit code 0 on a pass, 1 on a failure.

  Not part of scripts/Test.ps1 or CI: it publishes and starts a real process. Publish.ps1 runs it on
  every folder it publishes, before the zip.
.PARAMETER Exe
  The published folder to test, the one holding ReelCabin.Desktop.exe. Without it the script runs Publish.ps1 into a
  temporary folder, which runs this test on what it published, and deletes that folder after a pass. Like
  Publish.ps1, that refuses a working tree with uncommitted changes, so what is tested is a commit.
.PARAMETER Keep
  Keeps the run folder after a pass too, to look at the screenshot.
.EXAMPLE
  scripts/Test-Smoke.ps1 -Exe artifacts\ReelCabin-2026.12.10-80f713e-win-x64
.EXAMPLE
  scripts/Test-Smoke.ps1
#>
param(
    [string]$Exe,
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'

if (-not $Exe) {
    # Publish.ps1 is the one place that publishes, and it runs this test on its folder.
    $id = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $output = Join-Path ([IO.Path]::GetTempPath()) "reelcabin-smoke-publish-$id"
    try {
        & (Join-Path $PSScriptRoot 'Publish.ps1') -Output $output
    }
    catch {
        if (Test-Path -LiteralPath $output) { Write-Host "Published folder kept: $output" }
        throw
    }
    Remove-Item -LiteralPath $output -Recurse -Force
    return
}

$folder = (Resolve-Path -LiteralPath $Exe).Path
$program = Join-Path $folder 'ReelCabin.Desktop.exe'
if (-not (Test-Path -LiteralPath $program)) { throw "$folder holds no ReelCabin.Desktop.exe." }
Import-Module (Join-Path $PSScriptRoot 'OwnDesktop.psm1')

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$run = Join-Path ([IO.Path]::GetTempPath()) "reelcabin-smoke-$id"
$data = Join-Path $run 'data'
New-Item -ItemType Directory $data | Out-Null
# Mode ThisPc goes straight to the main window, as on a PC that already has a library, without first run. No update
# check, so the run needs no network. No key reminder, which would open the guide beside the main window. If one of
# these keys is renamed, check 1 fails and names the window that showed instead.
Set-Content -LiteralPath (Join-Path $data 'settings.json') `
    '{"mode":"ThisPc","checkForUpdates":false,"keyReminderOff":true}'
$outputLog = Join-Path $run 'output.log'
$errorLog = Join-Path $data 'error.log'
$screenshot = Join-Path $run 'main-window.png'

# The main window: titled ReelCabin and at least its minimum size (MainWindow.axaml), scaled by the window's DPI. The
# first-run window has the same title but is 520 wide.
$minWidth = 720
$minHeight = 480
# Blank: nearly every pixel close to one colour, or too few colours for any text. The empty Home page measures
# about 96% and 1,800 colours, a window that drew only its background 100% and a handful.
$flatLimit = 0.99
$fewestColours = 64

function Format-Windows($windows) {
    if (-not $windows) { return 'none' }
    return ($windows | ForEach-Object { $_.ToString() }) -join ', '
}

function Get-Head([string]$Path, [int]$From = 0) {
    $lines = @(Get-Content -LiteralPath $Path)
    return ($lines | Select-Object -Skip $From -First 15 | ForEach-Object { "      $_" }) -join "`n"
}

function Test-MainWindow($window) {
    $window.Title -eq 'ReelCabin' -and
        $window.Width * 96 -ge $minWidth * $window.Dpi -and $window.Height * 96 -ge $minHeight * $window.Dpi
}

$failures = [Collections.Generic.List[string]]::new()
$started = [Diagnostics.Stopwatch]::StartNew()
Write-Host "Smoke test of $program"
# DOTNET_DISABLE_GUI_ERRORS: the .NET host reports a missing runtime file in its output instead of in a message box,
# which nobody would see on the hidden desktop.
$environment = @{ REELCABIN_DATA_DIR = $data; DOTNET_DISABLE_GUI_ERRORS = '1' }
$app = [ReelCabin.OwnDesktopApp]::Start($program, '', $environment, $outputLog)
try {
    # 1. Alive after 10 s, with the main window and nothing else, answering.
    $main = $null
    if ($app.WaitForExit(10000)) {
        $code = $app.ExitCode
        $after = [math]::Round($started.Elapsed.TotalSeconds, 1)
        $failures.Add("1. The app exited after $after s with exit code $code (0x$($code.ToString('X8'))).")
    }
    else {
        $windows = @($app.Windows())
        $main = $windows | Where-Object { Test-MainWindow $_ } | Sort-Object { $_.Width * $_.Height } -Descending |
            Select-Object -First 1
        $others = @($windows | Where-Object { $_ -ne $main })
        if (-not $main) {
            $failures.Add('1. After 10 s there is no main window (a visible "ReelCabin" window of at least ' +
                "${minWidth}x$minHeight at 100% scaling). Windows found: $(Format-Windows $windows).")
        }
        elseif ($others) {
            $failures.Add("1. After 10 s other windows show beside the main window: $(Format-Windows $others). " +
                'Is a key in the seeded settings.json renamed?')
        }
        elseif (-not $app.Responds($main, 5000)) {
            $failures.Add("1. The main window's thread did not answer within 5 s: the app hangs.")
        }
    }

    # 2. The screenshot is not blank.
    if ($main) {
        $shot = $app.Capture($main, $screenshot)
        $flat = [math]::Round($shot.FlatShare * 100, 1)
        $measured = "$flat% of its pixels near #$($shot.Dominant), $($shot.Colours) colours"
        Write-Host "Main window $($shot.Width)x$($shot.Height): $measured"
        if ($shot.FlatShare -ge $flatLimit -or $shot.Colours -lt $fewestColours) {
            $failures.Add("2. The main window's screenshot is blank: $measured (blank from $($flatLimit * 100)% or " +
                "under $fewestColours colours). Screenshot: $screenshot")
        }
    }

    # 4. A clean exit when closed the way a user closes it.
    if ($main -and -not $app.HasExited) {
        $closing = [Diagnostics.Stopwatch]::StartNew()
        $app.Close($main)
        if (-not $app.WaitForExit(20000)) {
            $left = Format-Windows @($app.Windows())
            $app.Kill()
            $failures.Add('4. The app did not exit within 20 s of closing its main window, so it was ended. ' +
                "Windows still open: $left.")
        }
        elseif ($app.ExitCode -ne 0) {
            $failures.Add("4. Closing the main window ended the app with exit code $($app.ExitCode), not 0.")
        }
        else {
            Write-Host "Closed cleanly in $([math]::Round($closing.Elapsed.TotalSeconds, 1)) s, exit code 0"
        }
    }
}
finally {
    $app.Dispose()
}

# 3. No unhandled exception. Read once the app has gone, so whatever it wrote while closing counts too.
if (Test-Path -LiteralPath $errorLog) {
    $failures.Add("3. The app wrote an unhandled exception to $errorLog. First lines:`n$(Get-Head $errorLog)")
}
$crash = Select-String -LiteralPath $outputLog -Pattern 'Unhandled exception' -SimpleMatch | Select-Object -First 1
if ($crash) {
    $failures.Add("3. The app's output ($outputLog) reports an unhandled exception. First lines:`n" +
        (Get-Head $outputLog ($crash.LineNumber - 1)))
}

# 5. The built-in player's library, in a process of its own: a loaded DLL can't be deleted with the folder.
$libmpv = Join-Path $folder 'libmpv\libmpv-2.dll'
if (-not (Test-Path -LiteralPath $libmpv)) { $failures.Add("5. There is no $libmpv, so the built-in player isn't offered.") }
else {
    $said = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'libmpv\Test-Libmpv.ps1') -Dll $libmpv 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) { Write-Host $said.Trim() }
    else { $failures.Add("5. ${libmpv}: $($said.Trim())") }
}

$took = [math]::Round($started.Elapsed.TotalSeconds, 1)
if ($failures.Count -gt 0) {
    # Written before the throw, which PowerShell's error view would fold into one paragraph.
    Write-Host "The smoke test failed after $took s:`n  $($failures -join "`n  ")`nKept for a look: $run"
    throw "The smoke test failed. Kept for a look: $run"
}
if ($Keep) { Write-Host "Run folder kept: $run" }
else { Remove-Item -LiteralPath $run -Recurse -Force }
Write-Host "The smoke test passed in $took s."
