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

```bash
dotnet build
dotnet test --solution ReelCabin.sln -- --parallel none
```

`--parallel none` is needed because the headless Avalonia tests aren't reliable under default parallelism.
`scripts/Coverage.ps1` runs the tests with coverage and writes an HTML report to `coverage-report/`. Warnings are errors, and
the Meziantou analyzers run on every build.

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

The script prints where the desktop seat's log and the phone's test report are. Without it the tests are skipped.

## Projects

The solution has three projects under `src/`, each with a test project in `tests/`:

| Project | Covers |
| --- | --- |
| `ReelCabin.Desktop` | The Avalonia app. |
| `ReelCabin.Core` | The UI-free core: scanning, parsing, identification, TMDB, storage, player adapters. |
| `ReelCabin.Server` | The ASP.NET Core server behind [Sharing](../README.md#share), which the desktop app hosts. |

The app reaches the library through an interface, so a shared library on another PC can stand in for the local one.

## Android app

The Android app is in `android/` and builds with JDK 17 or newer (CI uses Temurin 21) and Android SDK 36:

```bash
cd android
./gradlew qualityCheck :app:assembleDebug
```

`qualityCheck` runs detekt, Android lint and the unit tests, which also decode the JSON samples the C# tests write to
`tests/fixtures/`. `scripts/release-android.ps1` builds the signed release APKs, commits the new version and tags it
`android-v<version>`, locally. It reads `RELEASE_KEYSTORE_PATH`, `RELEASE_STORE_PASSWORD`, `RELEASE_KEY_ALIAS` and
`RELEASE_KEY_PASSWORD` from `android/local.properties` or the environment, and stops without them. The passwords can
stay out of both: `scripts/release-android.ps1 -SavePassword` saves the keystore password in Windows Credential
Manager once, and later runs take it from there.
`./gradlew :app:assembleR8check` builds the same shrunk APKs signed with the debug key, as "ReelCabin R8" under its own
application id, to check R8's output without the release key.

## Hooks and test data

After a fresh clone, run `dotnet tool restore && dotnet husky install` once. The pre-commit hook scans staged changes for
secrets with [gitleaks](https://github.com/gitleaks/gitleaks) when it's installed. To point the app at a throwaway data folder,
for tests or screenshots, set the `REELCABIN_DATA_DIR` environment variable before starting it.

Bug reports and feature requests go to [Issues](https://github.com/feluminais/ReelCabin/issues).
