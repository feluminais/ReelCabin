#Requires -Version 7.6

<#
.SYNOPSIS
  Installs the minified Android app on a throwaway emulator and uses it against a test sharing server: the smoke test
  of the APK that ships.
.DESCRIPTION
  The JVM tests run the debug classes on a desktop JVM. This test runs an R8-minified APK on a real Android runtime,
  with real networking, real decoding and the real download job, so a missing keep rule, a broken manifest entry or
  a crash at startup fails here.

  The script builds the r8check APK (the release build signed with the debug key, see android/app/build.gradle.kts)
  unless -Apk names one, and builds ReelCabin.Server.Tests. It starts the LanHost test, which serves one playable
  25-second film over TLS on 127.0.0.1, and a new emulator made for this run only: its AVD lives in the run folder and
  is deleted at the end, so no AVD of yours is opened or changed. The emulator runs without a window, audio or cameras,
  on 4 cores with 3 GB at below-normal priority. Every adb command names its serial, so a phone plugged in meanwhile
  is never touched.

  Five stages, each judged from what the app shows:
    1. Connect: the invite and the account's password are typed in, and Home says it is connected to the server.
    2. Home: the film's title is on Home.
    3. Title page: opening it shows the title with Play and Download.
    4. Play: the player shows the film's duration and reaches at least 5 s from a fresh start.
    5. Download: the title page says Downloaded. The app says so only once the bytes it saved match the size the
       server sent.
  After the stages, the app's process must still run, Android's crash log must be empty, and the phone's log may not
  hold the address the film played from.

  On a pass the run folder is deleted. On a failure it is kept and printed: the stage and why, the last screen as
  layout JSON, a screenshot, the logcat, and LanHost's logs. Exit code 0 on a pass, 1 on a failure.

  Takes the lock and priority of scripts/Test.ps1 (HeavyJob.psm1) for the whole run, the emulator included. About
  2 minutes, plus the r8check build. Needs the Android SDK with the emulator, platform-tools, build-tools and the
  system image system-images/android-35/google_apis/x86_64, the android CLI on PATH, and Windows Hypervisor Platform.

  Not part of scripts/Test.ps1 or CI. scripts/release-android.ps1 runs it on the APK it releases.
.PARAMETER Apk
  An arm64-v8a APK to test instead of building r8check, such as the release-signed one. Its package and launch
  activity are read from the APK.
.PARAMETER Keep
  Keeps the run folder after a pass too.
.PARAMETER CheckOnly
  Checks only that the run has everything it needs, and fails as a run would when something is missing. Builds and
  starts nothing. scripts/release-android.ps1 checks this before its build.
.EXAMPLE
  scripts/Test-SmokeAndroid.ps1
.EXAMPLE
  scripts/Test-SmokeAndroid.ps1 -Apk android\app\build\outputs\apk\release\app-arm64-v8a-release.apk
#>
param(
    [string]$Apk,
    [switch]$Keep,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$started = [Diagnostics.Stopwatch]::StartNew()

# The film LanHost serves, made from FFmpeg's synthetic sources (LanHost.cs says how). Its player shows this duration.
$film = Join-Path $root 'tests\ReelCabin.Server.Tests\E2E\smoke-film.mkv'
$filmDuration = '0:25'
$systemImage = 'system-images/android-35/google_apis/x86_64'
# 3072 MB. Android swaps to compressed memory at either size, but a run at 2048 swapped out 590,000 pages against
# 113,000 at 3072 (measured 2026-12-11).
$memoryMb = 3072
$cores = 4
$permissions = 'com.android.permissioncontroller'

function Write-Step([string]$Text) {
    Write-Host ('{0,5:N0} s  {1}' -f $started.Elapsed.TotalSeconds, $Text)
}

# The SDK as Gradle finds it: ANDROID_HOME, then android/local.properties, then the default folder.
function Get-Sdk {
    $candidates = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT)
    $properties = Join-Path $root 'android\local.properties'
    if (Test-Path -LiteralPath $properties) {
        $line = Select-String -LiteralPath $properties -Pattern '^\s*sdk\.dir\s*=\s*(.+?)\s*$' | Select-Object -First 1
        if ($line) { $candidates += $line.Matches[0].Groups[1].Value -replace '\\\\', '\' -replace '\\:', ':' }
    }
    $candidates += Join-Path $env:LOCALAPPDATA 'Android\Sdk'
    $sdk = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $sdk) { throw 'No Android SDK found: set ANDROID_HOME or sdk.dir in android/local.properties.' }
    return $sdk
}

# Everything the run needs, checked before anything is built.
$sdk = Get-Sdk
$adb = Join-Path $sdk 'platform-tools\adb.exe'
$emulator = Join-Path $sdk 'emulator\emulator.exe'
$aapt2 = Get-ChildItem (Join-Path $sdk 'build-tools') -Filter 'aapt2.exe' -Recurse -ErrorAction SilentlyContinue |
    Sort-Object { [version]($_.Directory.Name -replace '-.*$', '') } -Descending | Select-Object -First 1
$imageDir = Join-Path $sdk ($systemImage -replace '/', '\')
$missing = @()
if (-not (Test-Path -LiteralPath $adb)) { $missing += "platform-tools (android sdk install platform-tools)" }
if (-not (Test-Path -LiteralPath $emulator)) { $missing += "the emulator (android sdk install emulator)" }
if (-not $aapt2) { $missing += "build-tools (android sdk install build-tools/36.0.0)" }
if (-not (Test-Path -LiteralPath (Join-Path $imageDir 'system.img'))) {
    $missing += "the system image $systemImage (android sdk install $systemImage)"
}
if (-not (Get-Command android -ErrorAction SilentlyContinue)) {
    $missing += 'the android CLI on PATH (https://developer.android.com/tools/agents)'
}
if (-not (Test-Path -LiteralPath $film)) { $missing += "the film $film" }
if ($missing) { throw "The Android smoke test needs $($missing -join ', and '). SDK: $sdk" }
if ($Apk) {
    $Apk = (Resolve-Path -LiteralPath $Apk).Path
}
$accel = & $emulator -accel-check 2>&1
if ($LASTEXITCODE -ne 0) { throw "The emulator cannot use hardware acceleration here:`n$($accel -join "`n")" }
if ($CheckOnly) { return }

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$run = Join-Path ([IO.Path]::GetTempPath()) "reelcabin-smoke-android-$id"
$hostDir = Join-Path $run 'host'
# The emulator's own home: the AVD, its adb key and the files the emulator keeps, all deleted after the run.
$emulatorHome = Join-Path $run 'emulator'
$avdName = 'ReelCabinSmoke'
New-Item -ItemType Directory $hostDir, (Join-Path $emulatorHome "avd\$avdName.avd") | Out-Null

Import-Module (Join-Path $PSScriptRoot 'HeavyJob.psm1')
$server = $null
$emulatorProcess = $null
$emulatorTree = @()
$serial = $null
$adbWasRunning = [bool](Get-Process adb -ErrorAction SilentlyContinue)
$stage = 'setup'
$failure = $null
$lastScreen = $null
$layoutError = ''
$focusedBounds = ''
$typing = [ordered]@{}

# The app's screen: every node of every application window, from `android layout`. It prints JSON on one line and may
# add a note about a newer CLI version, which is skipped.
# -Settled waits until the app is idle (about 3 s instead of 1), so input sent before has been handled.
function Get-Screen([switch]$Settled) {
    $idle = @(if (-not $Settled) { '--no-idle' })
    $output = @(android layout --device=$serial --flat @idle 2>&1 | ForEach-Object { "$_" })
    $json = $output | Where-Object { $_.StartsWith('[') } | Select-Object -First 1
    if (-not $json) {
        $script:layoutError = ($output | Select-Object -Last 3) -join ' '
        return @()
    }
    $script:layoutError = ''
    $script:lastScreen = $json
    $windows = $json | ConvertFrom-Json
    foreach ($window in $windows) {
        if ($window.type -ne 'APPLICATION') { continue }
        if ($window.focused) { $script:focusedBounds = $window.bounds }
        foreach ($node in $window.content) {
            $node | Add-Member -NotePropertyName window -NotePropertyValue $window -PassThru -Force
        }
    }
}

function Format-Screen($screen) {
    $shown = @($screen | ForEach-Object {
            if ($_.text) { $_.text } elseif ($_.'content-desc') { "[$($_.'content-desc')]" }
        })
    if (-not $shown) { return "nothing (android layout said: $script:layoutError)" }
    return $shown -join ' | '
}

# Polls the screen until $Test returns something for it, and returns that. A timeout fails the stage with what was on
# screen. Every step waits this way: nothing sleeps a fixed time and hopes.
function Wait-Screen([scriptblock]$Test, [string]$What, [int]$Seconds = 30) {
    $until = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $screen = @(Get-Screen)
        $found = & $Test $screen
        if ($found) { return $found }
        if ($until.Elapsed.TotalSeconds -gt $Seconds) {
            throw "Waited $Seconds s for $What. On screen: $(Format-Screen $screen)"
        }
        Start-Sleep -Milliseconds 300
    }
}

function Find-Text($screen, [string]$Text) { $screen | Where-Object text -eq $Text | Select-Object -First 1 }
function Find-Description($screen, [string]$Text) {
    $screen | Where-Object 'content-desc' -eq $Text | Select-Object -First 1
}
function Find-Field($screen) { $screen | Where-Object class -eq 'android.widget.EditText' | Select-Object -First 1 }

function Invoke-Adb {
    $output = & $adb -s $serial @args 2>&1
    if ($LASTEXITCODE -ne 0) { throw "adb -s $serial $($args -join ' ') failed: $($output -join ' ')" }
    return $output
}

function Invoke-Tap($node) {
    $x, $y = $node.center.Trim('[]').Split(',')
    Invoke-Adb shell input tap $x $y | Out-Null
}

# Types $Value into the field that $Find returns, then reads the field back once and fails the stage on any
# difference. Masked fields are read with the password shown.
# One `input text` command stamps all its key events with the time it starts (KeyCharacterMap::getEvents in AOSP)
# and injects them one after another, each waiting for the app. Android's input dispatcher drops any key event it
# delivers 10 s or more after its stamp (isStaleEvent in InputDispatcherPolicyInterface.h) and logs "Dropped event
# because it is stale.". On a loaded emulator a whole invite took over 10 s and lost its end. So the text goes in
# pieces of $Piece characters, each its own command, which took at most about 5 s under load (measured 2026-12-11).
# Nothing is read back, deleted or typed again between pieces.
function Set-FieldText([scriptblock]$Find, [string]$Value, [string]$Name, [int]$Piece = 40) {
    $field = Wait-Screen $Find "the $Name field"
    # Keys go to the focused view, and an empty field has no focus until it is tapped.
    if (-not "$($field.text)") { Invoke-Tap $field }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $slowest = 0.0
    for ($at = 0; $at -lt $Value.Length; $at += $Piece) {
        $part = $Value.Substring($at, [math]::Min($Piece, $Value.Length - $at))
        $pieceClock = [Diagnostics.Stopwatch]::StartNew()
        # input text ends its argument at a space: %s stands for one.
        Invoke-Adb shell input text ($part -replace ' ', '%s') | Out-Null
        $slowest = [math]::Max($slowest, $pieceClock.Elapsed.TotalSeconds)
    }
    $field = & $Find @(Get-Screen -Settled)
    $text = "$($field.text)"
    if ($text -cne $Value) {
        # Logcat was cleared after the install, so a stale drop found here happened during this run.
        $stale = @(Invoke-Adb logcat -d -s InputDispatcher:I |
                Where-Object { $_ -match 'Dropped event because it is stale' })
        $who = if ($stale) {
            "Android's input dispatcher dropped $($stale.Count) stale key event(s): the driver's pieces were too slow"
        }
        else { "Android's input dispatcher dropped no key event as stale: the app lost or changed the text" }
        $took = '{0:N1}' -f $slowest
        throw "The $Name field holds '$text' ($($text.Length) characters). Wanted '$Value' ($($Value.Length)). " +
            "$who. Slowest piece: $took s."
    }
    $script:typing[$Name] = '{0} characters in {1:N1} s, slowest piece {2:N1} s' -f $Value.Length,
        $clock.Elapsed.TotalSeconds, $slowest
    Write-Step "  $Name typed: $($script:typing[$Name])"
}

function Hide-Keyboard {
    if ((Invoke-Adb shell dumpsys input_method) -match 'mInputShown=true') {
        Invoke-Adb shell input keyevent KEYCODE_BACK | Out-Null
    }
}

function Get-Seconds([string]$Clock) {
    $total = 0
    foreach ($part in $Clock.Split(':')) { $total = $total * 60 + [int]$part }
    return $total
}

try {
    Enter-HeavyJob "scripts/Test-SmokeAndroid.ps1 in $root"

    $stage = 'build'
    if (-not $Apk) {
        Push-Location (Join-Path $root 'android')
        try {
            $gradle = HeavyJob\Invoke-Gradle (@(Get-GradleCaps) + ':app:assembleR8check' + '--console=plain')
        }
        finally {
            Pop-Location
        }
        if ($gradle.Code -ne 0) { throw "The r8check build failed ($($gradle.Code))." }
        $Apk = Join-Path $root 'android\app\build\outputs\apk\r8check\app-arm64-v8a-r8check.apk'
    }
    $project = Join-Path $root 'tests\ReelCabin.Server.Tests'
    Invoke-WithoutHandleInheritance {
        dotnet build $project --configuration Debug --nologo -v quiet @(Get-DotnetBuildCaps) | Out-Host
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
    $tests = Get-ChildItem (Join-Path $project 'bin\Debug') -Filter 'ReelCabin.Server.Tests.exe' -Recurse |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1

    $badging = & $aapt2.FullName dump badging $Apk 2>&1
    $package = [regex]::Match(($badging -join "`n"), "(?m)^package: name='([^']+)'").Groups[1].Value
    $activity = [regex]::Match(($badging -join "`n"), "(?m)^launchable-activity: name='([^']+)'").Groups[1].Value
    if (-not $package -or -not $activity) { throw "aapt2 found no package or launch activity in $Apk." }
    Write-Step "Testing $Apk ($package)"

    $stage = 'server'
    $env:REELCABIN_E2E_DIR = $hostDir
    $env:REELCABIN_E2E_FILM = $film
    try {
        $server = Invoke-WithoutHandleInheritance {
            Start-Process $tests.FullName -ArgumentList '-method', '*.LanHost.ServeUntilStopped' -PassThru `
                -NoNewWindow -RedirectStandardOutput (Join-Path $run 'host.log') `
                -RedirectStandardError (Join-Path $run 'host.err.log')
        }
    }
    finally {
        Remove-Item Env:REELCABIN_E2E_DIR, Env:REELCABIN_E2E_FILM
    }
    $ready = Join-Path $hostDir 'server.json'
    $until = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $ready)) {
        if ($server.HasExited) { throw "LanHost stopped before it was ready (exit code $($server.ExitCode))." }
        if ($until.Elapsed.TotalSeconds -gt 60) { throw 'LanHost was not ready within 60 s.' }
        Start-Sleep -Milliseconds 200
    }
    $info = Get-Content -LiteralPath $ready -Raw | ConvertFrom-Json
    $invite = (Get-Content -LiteralPath (Join-Path $hostDir 'emulator-invite.txt') -Raw).Trim()

    $stage = 'emulator'
    # An adb server this run starts outlives it, so it must not hold this script's output.
    Invoke-WithoutHandleInheritance { & $adb start-server 2>&1 | Out-Null }
    $attached = @(& $adb devices | Select-String '^(\S+)\s+\w+$' | ForEach-Object { $_.Matches[0].Groups[1].Value })
    $port = 5580..5598 | Where-Object { $_ % 2 -eq 0 } | Where-Object {
        "emulator-$_" -notin $attached -and
            -not (Get-NetTCPConnection -LocalPort $_, ($_ + 1) -State Listen -ErrorAction SilentlyContinue)
    } | Select-Object -First 1
    if (-not $port) { throw "No free emulator port between 5580 and 5598. Attached: $($attached -join ', ')" }
    $serial = "emulator-$port"

    $avdDir = Join-Path $emulatorHome "avd\$avdName.avd"
    Set-Content -LiteralPath (Join-Path $emulatorHome "avd\$avdName.ini") `
        "avd.ini.encoding=UTF-8`npath=$avdDir`ntarget=android-35"
    $tag = $systemImage.Split('/')[2]
    Set-Content -LiteralPath (Join-Path $avdDir 'config.ini') @"
AvdId=$avdName
avd.ini.encoding=UTF-8
abi.type=x86_64
hw.cpu.arch=x86_64
hw.cpu.ncore=$cores
hw.ramSize=$memoryMb
image.sysdir.1=$($systemImage -replace '/', '\')\
tag.id=$tag
target=android-35
PlayStore.enabled=false
hw.lcd.width=1080
hw.lcd.height=2400
hw.lcd.density=420
hw.keyboard=yes
hw.gpu.enabled=yes
hw.gpu.mode=auto
hw.camera.back=none
hw.camera.front=none
hw.audioInput=no
hw.audioOutput=no
hw.sdCard=no
disk.dataPartition.size=2G
fastboot.forceColdBoot=yes
"@
    # Below normal, which the emulator inherits from this process (Enter-HeavyJob set it). Its home, AVD folder and
    # settings are the run folder's, so nothing lands in ~/.android. -skip-adb-auth: the emulator has no copy of the
    # adb server's key there. -feature -QuickbootFileBacked: the guest's memory is not a file, which a cold boot
    # without snapshots never reads. The headless emulator has no window and so shares no clipboard with Windows.
    $arguments = @('-avd', $avdName, '-port', "$port", '-no-window', '-no-audio', '-no-boot-anim', '-no-snapshot',
        '-no-metrics', '-skip-adb-auth', '-cores', "$cores", '-memory', "$memoryMb", '-gpu', 'auto',
        '-camera-back', 'none', '-camera-front', 'none', '-netfast', '-feature', '-QuickbootFileBacked')
    $saved = @{}
    foreach ($name in 'ANDROID_AVD_HOME', 'ANDROID_EMULATOR_HOME', 'ANDROID_USER_HOME') {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    $env:ANDROID_AVD_HOME = Join-Path $emulatorHome 'avd'
    $env:ANDROID_EMULATOR_HOME = $emulatorHome
    $env:ANDROID_USER_HOME = $emulatorHome
    try {
        $emulatorProcess = Invoke-WithoutHandleInheritance {
            Start-Process $emulator -ArgumentList $arguments -PassThru -WindowStyle Hidden `
                -RedirectStandardOutput (Join-Path $run 'emulator.log') `
                -RedirectStandardError (Join-Path $run 'emulator.err.log')
        }
    }
    finally {
        foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    }
    $boot = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $children = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($emulatorProcess.Id)"
        $emulatorTree = @($emulatorProcess.Id) + @($children | ForEach-Object ProcessId)
        if ($emulatorProcess.HasExited) {
            throw "The emulator stopped while starting (exit code $($emulatorProcess.ExitCode)). See $run\emulator.log"
        }
        if ((& $adb -s $serial get-state 2>$null) -eq 'device' -and
            "$(& $adb -s $serial shell getprop sys.boot_completed 2>$null)".Trim() -eq '1') { break }
        if ($boot.Elapsed.TotalSeconds -gt 240) { throw 'The emulator did not finish booting within 240 s.' }
        Start-Sleep -Milliseconds 500
    }
    # The serial must belong to the emulator started here, not to anything that took the port meanwhile.
    $name = "$((Invoke-Adb emu avd name) | Select-Object -First 1)".Trim()
    if ($name -ne $avdName) { throw "$serial runs the AVD '$name', not this run's $avdName. Nothing was installed." }
    $qemu = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($emulatorProcess.Id)" |
        Where-Object Name -like 'qemu-system-*' | Select-Object -First 1
    $qemuProcess = Get-Process -Id $qemu.ProcessId
    Write-Step ('Emulator {0} booted in {1:N0} s' -f $serial, $boot.Elapsed.TotalSeconds)

    # Settings of this throwaway device only: no soft keyboard over the fields, no animations to wait out.
    Invoke-Adb shell settings put secure show_ime_with_hard_keyboard 0 | Out-Null
    foreach ($scale in 'window_animation_scale', 'transition_animation_scale', 'animator_duration_scale') {
        Invoke-Adb shell settings put global $scale 0 | Out-Null
    }
    Invoke-Adb install $Apk | Out-Null
    Invoke-Adb logcat -c | Out-Null
    $swapBefore = [long]("$(Invoke-Adb shell cat /proc/vmstat | Select-String '^pswpout ')".Split(' ')[1])
    # The first `android layout` on a new device installs the CLI's helper there, which can take a while after boot.
    $null = Wait-Screen { param($s) if ($s) { $true } } 'the first screen from android layout' 120
    Invoke-Adb shell am start -W -n "$package/$activity" | Out-Null

    $stage = '1. connect'
    # The stages find controls by the app's English texts and descriptions from android/app/src/main/res/values/
    # strings.xml. After a rename there, the stage waiting for the old text times out and prints what is on screen.
    # When Nearby discovery ends, its result moves the invite field. Use its position after that change.
    Set-FieldText {
        param($s)
        if (Find-Text $s 'Search again') { Find-Field $s }
    } $invite 'invite'
    Hide-Keyboard
    Invoke-Tap (Wait-Screen { param($s) Find-Text $s 'Continue' } 'Continue')
    $null = Wait-Screen { param($s) Find-Text $s 'Enter your password' } 'the password step' 60
    Invoke-Tap (Wait-Screen { param($s) Find-Description $s 'Show password' } 'Show password')
    Set-FieldText { param($s) Find-Field $s } $info.password 'password'
    Hide-Keyboard
    Invoke-Tap (Wait-Screen { param($s) Find-Text $s 'Connect' } 'Connect')
    $connected = "Connected to $($info.serverName)"
    $null = Wait-Screen { param($s) Find-Description $s $connected } "'$connected' on Home" 60
    Write-Step "1. Connected: '$connected'"

    $stage = '2. home'
    $tile = Wait-Screen { param($s) Find-Text $s $info.title } "'$($info.title)' on Home"
    Write-Step "2. '$($info.title)' is on Home"

    $stage = '3. title page'
    Invoke-Tap $tile
    $page = Wait-Screen { param($s)
        if ((Find-Text $s $info.title) -and (Find-Text $s 'Download')) { Find-Text $s 'Play' } } 'the title page'
    Write-Step "3. The title page shows '$($info.title)', Play and Download"

    $stage = '4. play'
    $cpuBefore = $qemuProcess.TotalProcessorTime
    $playClock = [Diagnostics.Stopwatch]::StartNew()
    Invoke-Tap $page
    $until = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $screen = @(Get-Screen)
        $times = @($screen | Where-Object { $_.text -match '^\d+:\d\d$' } |
            Sort-Object { [int]$_.bounds.TrimStart('[').Split(',')[0] })
        $problem = $screen | Where-Object { $_.text -in "This file can't be played", "The player couldn't start" }
        if ($problem) { throw "The player says '$($problem.text)'." }
        if ($times.Count -eq 0) {
            # The controls hide on their own. A tap on the picture shows them again, above the centre buttons.
            if ($focusedBounds -match '\[(\d+),(\d+)\]\[(\d+),(\d+)\]') {
                $x = [int](([int]$Matches[1] + [int]$Matches[3]) / 2)
                $y = [int]([int]$Matches[2] + ([int]$Matches[4] - [int]$Matches[2]) * 0.3)
                Invoke-Adb shell input tap $x $y | Out-Null
            }
        }
        # The test library has no saved progress. With no seek input, a position of 5 s proves the film played,
        # even if this is the first layout to show the duration and the short film has already ended.
        elseif ($times.Count -ge 2 -and $times[-1].text -eq $filmDuration -and (Get-Seconds $times[0].text) -ge 5) {
            Write-Step "4. Playback reached $($times[0].text) of $filmDuration"
            break
        }
        if ($until.Elapsed.TotalSeconds -gt 40) {
            throw "In 40 s playback did not reach 5 s of the $filmDuration film. On screen: $(Format-Screen $screen)"
        }
        Start-Sleep -Milliseconds 300
    }
    $qemuProcess.Refresh()
    $playCores = ($qemuProcess.TotalProcessorTime - $cpuBefore).TotalSeconds / $playClock.Elapsed.TotalSeconds

    $stage = '5. download'
    Invoke-Adb shell input keyevent KEYCODE_BACK | Out-Null
    Invoke-Tap (Wait-Screen { param($s) Find-Text $s 'Download' } 'Download on the title page')
    # The first download asks for the notification permission. The answer changes nothing for the download.
    $null = Wait-Screen { param($s)
        $allow = $s | Where-Object { $_.'resource-id' -eq "$permissions`:id/permission_allow_button" }
        if ($allow) { Invoke-Tap $allow; return $null }
        Find-Text $s 'Downloaded' } "'Downloaded' on the title page" 90
    Write-Step '5. Downloaded'

    $stage = 'no crash'
    $crashes = @(Invoke-Adb logcat -d -b crash | Where-Object { $_ -match [regex]::Escape($package) })
    if ($crashes) { throw "Android's crash log names the app:`n$($crashes -join "`n")" }
    $alive = "$(& $adb -s $serial shell pidof $package)".Trim()
    if (-not $alive) { throw "The app's process is gone at the end." }
    # libmpv writes the address of every file it opens to the phone's log unless it is told not to.
    $stage = 'private log'
    $named = @(Invoke-Adb logcat -d | Where-Object { $_ -match 'http://127\.0\.0\.1:\d+/' })
    if ($named) { throw "The phone's log has the film's address in $($named.Count) lines, the first: $($named[0])" }
    $swapAfter = [long]("$(Invoke-Adb shell cat /proc/vmstat | Select-String '^pswpout ')".Split(' ')[1])
    $qemuProcess.Refresh()
    Write-Step ('Emulator: {0:N0} CPU s in all, {1:N1} cores while playing, peak {2:N1} GB, {3} pages swapped out' -f
        $qemuProcess.TotalProcessorTime.TotalSeconds, $playCores, ($qemuProcess.PeakWorkingSet64 / 1GB),
        ($swapAfter - $swapBefore))
}
catch {
    $failure = "Stage $stage failed: $($_.Exception.Message)"
    if ($serial -and $emulatorProcess -and -not $emulatorProcess.HasExited) {
        try {
            if ($lastScreen) { Set-Content -LiteralPath (Join-Path $run 'screen.json') $lastScreen }
            android screen capture --device=$serial -o (Join-Path $run 'screen.png') 2>&1 | Out-Null
            & $adb -s $serial logcat -d 2>&1 | Out-File -LiteralPath (Join-Path $run 'logcat.txt')
            & $adb -s $serial logcat -d -b crash 2>&1 | Out-File -LiteralPath (Join-Path $run 'crash.txt')
        }
        catch {
            $failure += " (Saving the evidence failed too: $($_.Exception.Message))"
        }
    }
}
finally {
    if ($emulatorProcess -and -not $emulatorProcess.HasExited) {
        & $adb -s $serial emu kill 2>&1 | Out-Null
    }
    foreach ($processId in $emulatorTree) {
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if ($process -and -not $process.WaitForExit(30000)) { $process.Kill() }
    }
    if ($server) {
        New-Item -ItemType File (Join-Path $hostDir 'stop') -Force | Out-Null
        if (-not $server.WaitForExit(15000)) { $server.Kill() }
    }
    # A phone plugged in or Android Studio opened during the run uses the same adb server, so it is stopped only when
    # this script started it and no other device is attached once the emulator is gone. adb can list the stopped
    # emulator as offline for a while, so its own serial does not count.
    if (-not $adbWasRunning) {
        $attached = @(& $adb devices 2>$null | Select-Object -Skip 1 |
            Where-Object { $_.Trim() -and $_.Split("`t")[0] -ne $serial })
        if (-not $attached) { & $adb kill-server 2>&1 | Out-Null }
    }
    Remove-Item -LiteralPath $emulatorHome -Recurse -Force -ErrorAction SilentlyContinue
    Exit-HeavyJob
}

$took = [math]::Round($started.Elapsed.TotalSeconds)
if ($failure) {
    Write-Host "The Android smoke test failed after $took s.`n  $failure`nKept for a look: $run"
    throw "The Android smoke test failed. Kept for a look: $run"
}
foreach ($name in $typing.Keys) { Write-Host "Typed the $name`: $($typing[$name])" }
if ($Keep) { Write-Host "Run folder kept: $run" }
else { Remove-Item -LiteralPath $run -Recurse -Force }
Write-Host "The Android smoke test passed in $took s."
