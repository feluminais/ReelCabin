#Requires -Version 7.6

<#
.SYNOPSIS
    Builds the self-contained win-x64 folder of ReelCabin and zips it, so a PC with no .NET can run it.

.DESCRIPTION
    Refuses to run when the working tree has uncommitted changes, so a zip always matches a commit. The folder carries
    .NET and ASP.NET Core (the desktop app hosts the sharing server), a small ffprobe (Build-Ffprobe.ps1, which needs
    Docker Desktop the first time and after the FFmpeg version changes) and libmpv for the built-in player
    (Get-Libmpv.ps1, which downloads it the first time and after its version changes). It holds no debug
    symbols and none of your data: a published app keeps its library, settings and certificate under
    %LOCALAPPDATA%\ReelCabin, never beside the exe.
    Nothing is signed, so Windows SmartScreen warns once on the first start.

    Before the zip, Test-Smoke.ps1 starts the published app on a desktop of its own and a new data folder and checks
    that it shows its main window and closes cleanly. A publish whose app does not start fails there. The publish runs
    at below-normal priority with the build limits and the one-run-at-a-time lock of scripts/Test.ps1 (HeavyJob.psm1).

.PARAMETER Version
    The version in the file name. Defaults to the date and the short commit, such as 2026.11.05-23074c7.

.PARAMETER Output
    Where the folder and the zip go. Defaults to artifacts\ in the repository, which git ignores.
    A relative path is taken from the repository root, not from where you run the script.
#>
param(
    [string]$Version,
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Import-Module (Join-Path $PSScriptRoot 'HeavyJob.psm1')
Push-Location -LiteralPath $root
try {

$dirty = git status --porcelain --untracked-files=all
if ($LASTEXITCODE -ne 0) { throw 'git status failed.' }
if ($dirty) { throw "The working tree has uncommitted changes. Commit or stash them first:`n$($dirty -join "`n")" }
# After the check above, so a tree that cannot be published is refused at once instead of after a wait in line.
Enter-HeavyJob "scripts/Publish.ps1 in $root"

if (-not $Version) {
    $sha = (git rev-parse --short HEAD).Trim()
    $Version = "$(Get-Date -Format 'yyyy.MM.dd')-$sha"
}
if (-not $Output) { $Output = 'artifacts' }
# A full path, from the repository root: the checks below cut the folder's path off each file's.
if (-not [System.IO.Path]::IsPathRooted($Output)) { $Output = Join-Path $root $Output }
$Output = [System.IO.Path]::GetFullPath($Output)

$name = "ReelCabin-$Version-win-x64"
$folder = Join-Path $Output $name
$zip = Join-Path $Output "$name.zip"
New-Item -ItemType Directory -Force -Path $Output | Out-Null
if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }

# ReelCabinNoShortcut: a publish builds first, and a build would move the desktop shortcut to this folder.
dotnet publish src/ReelCabin.Desktop -c Release -r win-x64 --self-contained true -o $folder `
    -p:ReelCabinNoShortcut=true -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version @(Get-DotnetBuildCaps)
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

# ffprobe reads durations and tracks. Build-Ffprobe.ps1 builds it once and reuses it while the pinned version holds.
# The copy it reuses stays in the repository's artifacts\ffprobe whatever -Output is, so a publish into another folder,
# as Test-Smoke.ps1 makes, does not build it again.
$ffprobe = Join-Path $root 'artifacts\ffprobe'
& (Join-Path $PSScriptRoot 'Build-Ffprobe.ps1') -Output $ffprobe
Copy-Item -LiteralPath $ffprobe -Destination (Join-Path $folder 'ffprobe') -Recurse

# libmpv plays videos in the built-in player. Kept in artifacts\libmpv, like ffprobe.
$libmpv = Join-Path $root 'artifacts\libmpv'
& (Join-Path $PSScriptRoot 'Get-Libmpv.ps1') -Output $libmpv
Copy-Item -LiteralPath $libmpv -Destination (Join-Path $folder 'libmpv') -Recurse

# The folder must hold the runtimes, and nothing a user or this repository's tooling left behind.
foreach ($needed in 'ReelCabin.Desktop.exe', 'hostfxr.dll', 'coreclr.dll', 'Microsoft.AspNetCore.dll', 'Microsoft.AspNetCore.Server.Kestrel.Core.dll', 'ffprobe\ffprobe.exe', 'ffprobe\LICENSE.txt',
    'libmpv\libmpv-2.dll', 'libmpv\README.txt', 'libmpv\LGPL-2.1.txt', 'libmpv\LGPL-3.txt', 'libmpv\GPL-3.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $folder $needed))) { throw "The published folder has no $needed." }
}
# A package can bring its own symbols (libHarfBuzzSharp.pdb). The app ships none.
Get-ChildItem -LiteralPath $folder -Recurse -Force -Filter *.pdb | Remove-Item -Force

# Before the check below, which then also catches a file the app writes beside itself.
& (Join-Path $PSScriptRoot 'Test-Smoke.ps1') -Exe $folder

$unwanted = Get-ChildItem -LiteralPath $folder -Recurse -Force | ForEach-Object {
    $relative = $_.FullName.Substring($folder.Length).TrimStart([char]92)
    if ($_.Extension -in '.db', '.sqlite', '.pfx', '.bin' -or $_.Name -in 'settings.json', 'pending-progress.json' -or
        $relative -match '(^|[\\/])(\.claude|\.superpowers|docs)([\\/]|$)') { $relative }
}
if ($unwanted) { throw "The published folder holds files that should not ship:`n$($unwanted -join "`n")" }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$megabytes = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)
Write-Host "Wrote $zip ($megabytes MB)"

}
finally {
    Exit-HeavyJob
    Pop-Location
}
