# Development

Running from source needs the .NET 10 SDK:

```bash
git clone https://github.com/feluminais/ReelCabin
cd ReelCabin
dotnet run --project src/ReelCabin.Desktop
```

Building also keeps a ReelCabin shortcut on your desktop pointed at the latest build. A build in a linked git worktree
leaves the shortcut alone. Set `ReelCabinNoShortcut=true` to skip it everywhere.

## Build and test

The scripts need PowerShell 7.6 or later (`pwsh`) and refuse to start in an older one. The .NET suites need the .NET 10
SDK. The Android suite also needs JDK 21 and Android SDK 37, found through `ANDROID_HOME` or `sdk.dir` in
`android/local.properties`. [Android app](#android-app) has the details. Without them, run only the .NET suites:

```powershell
scripts/Test.ps1 -Suite core,desktop,server
```

With everything in place, run every suite:

```powershell
scripts/Test.ps1
```

`scripts/Test.ps1` builds, then runs the .NET tests and the Android checks. It leaves the PC usable meanwhile: it runs at
below-normal priority with the worker caps that `scripts/HeavyJob.psm1` sets, and runs one build or test run at a
time, so a second run waits for the first. A .NET test run still going after 20 minutes is stopped with everything it
started. The run then fails with "(time limit)" after the name of what was stopped, so a hung test can't keep the
other runs waiting.

| Switch | Does |
| --- | --- |
| `-Suite core`, `-Suite desktop,server` | Only those suites: `core`, `desktop`, `server`, `android` or `all` (the default). |
| `-Filter MediaFileRulesTests` | Only that test class or method (`Class.Method` or a fully qualified name). On Android it skips detekt and lint and compares the screenshots of the tests it runs. |
| `-Record` | Android: writes the screenshot baselines again instead of comparing against them, for all screenshot tests or those `-Filter` names. |
| `-Coverage` | Also collects .NET code coverage into `TestResults/`. |
| `-Trx` | Also writes a TRX report with each .NET test's duration into `TestResults/`, one file a test project. |
| `-Full` | Lifts the worker limits of the .NET build and Gradle when the PC is free. |

A run of all three .NET suites starts them side by side, and each runs one test at a time: tests that wait on real
time fail under load, and the headless Avalonia tests share one dispatcher.

`scripts/Coverage.ps1` runs the tests with coverage, writes an HTML report to `coverage-report/` and fails when the
line coverage of `ReelCabin.Core` or `ReelCabin.Server` is under the floor that `scripts/Test-CoverageFloor.ps1` sets.
A line counts as covered when any test project covers it, and Desktop has no floor. The Coverage workflow on GitHub
runs the same check every Monday and on demand.
`scripts/Test-CoverageFloor.ps1 -Floor 90` checks the files a run already left in `TestResults/` against another
floor. Warnings are errors, and the Meziantou analyzers run on every build.

On GitHub, the Windows app workflow builds with `dotnet` and tests with `scripts/Test.ps1 -Trx`, without the run
lock, the lower priority or the build caps. When a test fails there, the run keeps each test project's TRX report for
7 days: download `test-reports` from the run's artifacts.

## Frame baselines

`GoldenTests` in the Desktop tests compares four frames pixel for pixel with the PNGs in
`tests/ReelCabin.Desktop.Tests/Golden/Frames/`: Home in the Dark and Light themes, and a show and Movies in Dark. The
pages show a made-up library with drawn posters and fixed dates, with Windows' animation effects off so nothing moves.

A frame that differs fails with the number of changed pixels and where they are. The actual frame, the baseline and a
difference picture with the changed pixels in magenta go to `TestResults/golden/` of the checkout that was built. When
the change is intended, record the baselines again and look at every changed PNG before committing it:

```powershell
$env:REELCABIN_GOLDEN_RECORD = '1'
scripts/Test.ps1 -Suite desktop -Filter GoldenTests
Remove-Item Env:REELCABIN_GOLDEN_RECORD
```

A recording run writes only the frames that changed, into the source tree, and reports each as a skipped test that
names the file. Text is drawn with the fonts Windows has installed, so a Windows update that changes them also needs a
new recording. GitHub's runners have other fonts, so the frame tests skip there.

## Real-player tests

The real-player tests start each supported player and check that ReelCabin plays, drives and follows it. They need a
lab folder that holds a 60-second `video.mkv` and portable player builds in `<player id>\<version>\`; name it with
`-Lab` or `REELCABIN_PLAYER_LAB`. `scripts/Test-RealPlayers.ps1` runs them on a Windows desktop of their own, where
no player window shows or takes the focus. A full run takes about 13 minutes:

```powershell
scripts/Test-RealPlayers.ps1
```

| Switch | Runs |
| --- | --- |
| `-Only vlc`, `-Only vlc/3.0.24`, `-Only mpv.net,kodi` | Those players or builds. |
| `-Class RoomFlowTests` | Those test classes. |
| `-StoreApps` | Media Player, Movies & TV and Kodi from the Microsoft Store, which Windows opens on your own desktop. Their windows go to a second monitor when there is one. About 2 minutes. |
| `-Visible` | On your own desktop, to watch a player. |

The player ids are listed in `tests/ReelCabin.Core.Tests/RealPlayers/PlayerLab.cs`, and the version each player was
last tested with is in [players.md](players.md).

## Phone-to-PC tests

The phone-to-PC tests run the phone app's download queue and watch-together seat against the real sharing server, with
a desktop seat that joins any room the phone opens. Everything runs on `127.0.0.1`, so nothing reaches the home
network. They take about a minute and need the Android SDK (`ANDROID_HOME` or `android/local.properties`):

```powershell
scripts/Test-E2E.ps1
```

The script prints where the phone's test report is, and after a failure the folder with the server's and the desktop
seat's logs. A run without the script skips these tests.
On GitHub, the Phone-to-PC workflow runs the same script on every push and pull request that changes more than docs.
There it takes no run lock and runs at normal priority without the worker limits.

## Smoke test of the published app

Every test above runs the code from a test host. `scripts/Test-Smoke.ps1` starts the app as it ships, from a published
folder, so a missing native library, a file the publish left out or a crash on a real window shows up before a
release:

```powershell
scripts/Test-Smoke.ps1 -Exe artifacts\ReelCabin-<version>-win-x64
scripts/Test-Smoke.ps1
```

The app runs on a Windows desktop of its own, so no window shows or takes the focus, with a new data folder in
`%TEMP%`. Your own library and settings are never read. `Get-Help scripts/Test-Smoke.ps1` lists what a pass needs
and what a failure keeps.

Without `-Exe` the script runs `scripts/Publish.ps1` into a temporary folder and deletes it after a pass. Like
`Publish.ps1`, it then refuses a working tree with uncommitted changes, so commit first. A run takes about 10 seconds
on a published folder and about 30 seconds with the publish. It isn't part of `scripts/Test.ps1` or CI,
because it publishes and starts a real process. `Publish.ps1` runs it on every folder it publishes.

## Smoke test of the Android app

The Android unit tests run the debug classes on a desktop JVM. `scripts/Test-SmokeAndroid.ps1` runs the shrunk APK
on a real Android system instead, so a missing R8 keep rule, a broken manifest entry or a crash at startup shows up
before a release:

```powershell
scripts/Test-SmokeAndroid.ps1
scripts/Test-SmokeAndroid.ps1 -Apk android\app\build\outputs\apk\release\app-arm64-v8a-release.apk
scripts/Test-SmokeAndroid.ps1 -CheckOnly
```

Without `-Apk` it builds the `r8check` APK, which needs no release key. On a new emulator made for this run, the app
connects to the same test sharing server as the phone-to-PC tests, then opens, plays and downloads a test film. Your
own emulators are never opened. `Get-Help scripts/Test-SmokeAndroid.ps1` lists the stages a pass needs, the
emulator's size and what a failure keeps.

It needs:

- the Android SDK with the emulator, platform-tools and build-tools, and the system image
  `system-images/android-35/google_apis/x86_64` (`android sdk install system-images/android-35/google_apis/x86_64`),
- the `android` command-line tool on `PATH`, which reads the screen,
- Windows Hypervisor Platform, so the emulator runs accelerated.

A missing piece stops the script before it builds anything, with the package to install. `-CheckOnly` runs only that
check. A run takes about 2 minutes plus the build, and holds the same run lock as the tests. The app is built for
phones (arm64), so the emulator translates its code. A pass shows the app works on Android 15. It doesn't show the
speed or the video decoders of a real phone.

It isn't part of `scripts/Test.ps1` or CI. `scripts/release-android.ps1` checks its needs before the release build,
then runs it on the release APK it has just built, before anything is committed or tagged.

## Projects

The solution has four projects under `src/`. The first three have a test project each in `tests/`:

| Project | Covers |
| --- | --- |
| `ReelCabin.Desktop` | The Avalonia app. |
| `ReelCabin.Core` | The UI-free core: scanning, parsing, identification, TMDB, storage, player adapters. |
| `ReelCabin.Server` | The ASP.NET Core server behind [Sharing](../README.md#share), which the desktop app hosts. |
| `ReelCabin.Addons.Contracts` | The interfaces an [addon](#addons) is built against. |

The app reaches the library through an interface, so a shared library on another PC can stand in for the local one.

## Addons

An addon is a module the desktop app loads from the `addons` folder in its data folder
(`%LOCALAPPDATA%\ReelCabin`, or `REELCABIN_DATA_DIR`). `Core/Addons` loads them, and the **Addons** page adds and
removes them.

A package is a zip named `.rcmod` with `manifest.json` at its root:

```json
{
  "id": "example",
  "name": "Example",
  "version": "1.0.0",
  "apiVersion": 1,
  "minAppVersion": "0.9.0",
  "description": "What it adds, in one line",
  "entryAssembly": "Example.dll"
}
```

The entry assembly has one public class that implements `IAddon` from `ReelCabin.Addons.Contracts`. The other
interfaces it implements are its hooks:

| Hook | What the app asks it |
| --- | --- |
| `IQualityAddon` | A film's stream at a lower quality. |
| `IRatingsAddon` | The ratings given on this PC, to keep and to list. |
| `IOtherMediaAddon` | Names, groups and pictures of videos that are no movies or shows. |

An addon can't add routes to the server: the server signs the caller in, checks access and applies its limits, then
calls the hook with a file path. It can't add pages either. The app has the page for each hook, and shows it while a module
with that hook runs.

- Each module has its own `AssemblyLoadContext`. The contracts assembly always comes from the app, and any other DLL
  from the package first.
- A module has the same rights as the app, so nothing runs until someone agrees to that exact file. Its SHA-256 is kept
  in `settings.json`, and a changed file asks again.
- `apiVersion` must equal `AddonApi.Version`. Raise that number when a contract changes in a way that breaks modules
  built for the old one.
- A module that doesn't start within 30 seconds, or throws anything but an `AddonException`, is marked as failed and not
  called again until someone enables it. If the app goes down while a module starts, the next launch leaves that module
  off.
- A module's own settings are strings under `addons.<id>.options` in `settings.json`.

`tests/ReelCabin.TestAddon` is a small module the tests pack and load. `RealAddonTests` plays a video through the real
server with a real quality module, and runs only when `REELCABIN_QUALITY_ADDON` names a package and
`REELCABIN_QUALITY_FILM` a video.

## Windows release

`scripts/Build-Installer.ps1 -Version 0.1.0` writes the portable zip, the installer and their checksums to `artifacts/`.
It needs Inno Setup 6 and, the first time, Docker Desktop running: `scripts/Build-Ffprobe.ps1` builds a small ffprobe
(about 6 MB, LGPL) from the FFmpeg release pinned at its top, with only the parts ReelCabin reads, and the release
ships it in `ffprobe/`. The app uses that one unless `FfprobePath` in `settings.json` names another. A build from
source looks for `ffprobe` on `PATH`. The ffprobe build is kept in `artifacts/ffprobe` and reused.

The release also ships libmpv in `libmpv/`, which the built-in player plays with.
`scripts/Get-Libmpv.ps1` downloads the LGPL build pinned at its top (30 MB, 100 MB unpacked), checks its SHA-256 and
keeps it in `artifacts/libmpv`. Run it once to have the player in a build from source: the build copies the library
beside the app. Without it the app builds, runs and passes its tests, and doesn't offer the built-in player. The
builds it comes from are deleted after 30 days, so the downloaded archive stays in `artifacts/`.
`Get-Help scripts/Get-Libmpv.ps1` says how to use a kept copy on another PC or move to a newer build.

Before it writes the zip, `scripts/Publish.ps1` runs the [smoke test](#smoke-test-of-the-published-app) on the
published folder, and a publish whose app doesn't start fails. Like the tests, the publish runs at below-normal
priority and waits for any other build or test run to finish first.

## Android app

The Android app is in `android/` and builds with JDK 21 and Android SDK 37. The unit tests draw the screens on the JVM
with Robolectric at API 36, which needs Java 21:

```powershell
scripts/Test.ps1 -Suite android
```

It builds the debug APK and runs `qualityCheck`: detekt, Android lint and the unit tests, which also decode the JSON
samples the C# tests write to `tests/fixtures/`. The screen tests tap through each screen with its real view model.
Each `@Preview` is also a screenshot test, and `qualityCheck` compares it with its baseline PNG in
`android/app/src/test/screenshots/`. When a screen changes on purpose, `scripts/Test.ps1 -Suite android -Record` writes
the baselines again. Look over the changed PNGs before committing them. A failed comparison leaves the new image and a
`_compare.png` beside it in `android/app/build/outputs/roborazzi/`.

Most tests stand in for the downloads database with `FakeDownloadDb`. `DownloadDbContract` runs the same tests on the
fake and on the real Room database in memory, so where the two answer a case the contract covers differently, a test
fails.

`qualityCheck` also measures line coverage with Kover and fails under 69%. Generated code and previews are left out.
The report is `android/app/build/reports/kover/reportDebug.xml`.

On GitHub, the Android workflow runs `qualityCheck` and builds the debug APK with Gradle directly, without the local
limits. It runs on Windows because the screenshots render differently on each operating system and the baselines are
recorded on Windows. When it fails there, the run keeps for 7 days each changed screenshot with its `_compare.png`,
Roborazzi's summary, the test reports and, when the tests passed, the coverage report: download `android-test-reports`
from the run's artifacts.

`scripts/release-android.ps1` makes a release locally. It refuses a working tree with uncommitted changes, a next
version whose tag already exists, and a PC that lacks what the [smoke test](#smoke-test-of-the-android-app) needs.
Then, under the same run lock as the tests, it runs `qualityCheck`, raises the version, builds the signed release APKs
and runs the smoke test on the arm64 one. A failed build or smoke test puts the old version back. After a pass it
copies the APKs to the repository root, commits the new version and tags it `android-v<version>`.
`Get-Help scripts/release-android.ps1` lists the steps.

It reads `RELEASE_KEYSTORE_PATH`, `RELEASE_STORE_PASSWORD`, `RELEASE_KEY_ALIAS` and `RELEASE_KEY_PASSWORD` from
`android/local.properties` or the environment, and the release build fails without them. The passwords can
stay out of both: `scripts/release-android.ps1 -SavePassword` saves the keystore password in Windows Credential
Manager once, and later runs take it from there.
`./gradlew :app:assembleR8check` builds the same shrunk APKs signed with the debug key, as "ReelCabin R8" under its own
application id, to check R8's output without the release key.

## Hooks and test data

After a fresh clone, run `dotnet tool restore && dotnet husky install` once. The pre-commit hook scans staged changes for
secrets with [gitleaks](https://github.com/gitleaks/gitleaks) when it's installed. To point the app at a throwaway data folder,
for tests or screenshots, set the `REELCABIN_DATA_DIR` environment variable before starting it.

Bug reports and feature requests go to [Issues](https://github.com/feluminais/ReelCabin/issues).
