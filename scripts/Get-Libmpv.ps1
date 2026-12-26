#Requires -Version 7.6

<#
.SYNOPSIS
    Fetches the libmpv-2.dll that the built-in player runs on.

.DESCRIPTION
    Downloads the pinned LGPL build of zhongfly/mpv-winbuild from GitHub, checks its SHA-256 and unpacks the DLL to
    artifacts\libmpv. It does nothing when that folder already holds the pinned version. Publish.ps1 calls this
    script. A build from source finds the DLL there too. Without it the app builds, runs and passes its tests, and
    doesn't offer the built-in player.

    zhongfly/mpv-winbuild deletes its releases after 30 days. The downloaded file stays in artifacts, so this PC can
    unpack it again. On another PC, copy that file and pass -Archive, or move the pin:
      1. Open https://github.com/zhongfly/mpv-winbuild/releases and pick a release with an
         mpv-dev-lgpl-x86_64-<date>-git-<commit>.7z. Not the v3 file, which needs a newer processor, and not a name
         without lgpl, which is GPL.
      2. Set $Release and $File below to its tag and file name, and $Sha256 to the hash GitHub shows beside the file.
      3. Run scripts\Get-Libmpv.ps1, then scripts\Test.ps1 -Suite core,desktop -Filter BuiltIn.

.PARAMETER Output
    Where libmpv-2.dll, its licences and README.txt go. Defaults to artifacts\libmpv in the repository.

.PARAMETER Archive
    A copy of the pinned .7z already on this PC, used in place of the download. Its hash is checked the same way.
    Defaults to the one an earlier run left beside the output folder.

.PARAMETER Force
    Unpacks again even when the output is up to date.
#>
param(
    [string]$Output,
    [string]$Archive,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$Release = '2026-12-25-af4a2cd749'
$File = 'mpv-dev-lgpl-x86_64-20261225-git-af4a2cd749.7z'
$Sha256 = 'f50b754efb9a9dbb86e24c203e4a3bb3aee4fc60968061d75882cf8efdc9db79'
$Url = "https://github.com/zhongfly/mpv-winbuild/releases/download/$Release/$File"

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (-not $Output) { $Output = 'artifacts\libmpv' }
if (-not [System.IO.Path]::IsPathRooted($Output)) { $Output = Join-Path $root $Output }
$Output = [System.IO.Path]::GetFullPath($Output)
$notices = Join-Path $PSScriptRoot 'libmpv'

# The stamp sits beside the output folder, so it never ships with it.
$stampFile = "$Output.stamp"
$stamp = "$File $Sha256"
$dll = Join-Path $Output 'libmpv-2.dll'
if (-not $Force -and (Test-Path -LiteralPath $dll) -and (Test-Path -LiteralPath $stampFile) -and
    (Get-Content -LiteralPath $stampFile -Raw).Trim() -eq $stamp) {
    Write-Host "libmpv $Release is up to date in $Output"
    return
}

$kept = Join-Path (Split-Path -Parent $Output) $File
if (-not $Archive -and (Test-Path -LiteralPath $kept) -and (Get-FileHash -LiteralPath $kept).Hash -eq $Sha256) { $Archive = $kept }

$work = Join-Path ([System.IO.Path]::GetTempPath()) "reelcabin-libmpv-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory -Path $work | Out-Null
try {
    if (-not $Archive) {
        $Archive = Join-Path $work $File
        Write-Host "Downloading $Url"
        try {
            Invoke-WebRequest -Uri $Url -OutFile $Archive
        }
        catch [Microsoft.PowerShell.Commands.HttpResponseException] {
            if ($_.Exception.Response.StatusCode -ne [System.Net.HttpStatusCode]::NotFound) { throw }
            throw "$File is no longer on GitHub ($Url). Pin a newer build: Get-Help scripts\Get-Libmpv.ps1 says how. " +
                'A copy you kept works with -Archive.'
        }
    }

    $actual = (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
    if ($actual -ne $Sha256) { throw "$Archive isn't the pinned file. Its SHA-256 is $($actual.ToLowerInvariant()), not $Sha256." }

    # Windows' own tar reads 7z.
    $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
    & $tar -xf $Archive -C $work 'libmpv-2.dll'
    $unpacked = Join-Path $work 'libmpv-2.dll'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $unpacked)) { throw "Couldn't unpack libmpv-2.dll from $Archive." }

    # A new version replaces the archive of the one before.
    if ($Archive -eq (Join-Path $work $File)) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Output) | Out-Null
        Get-ChildItem -LiteralPath (Split-Path -Parent $Output) -Filter 'mpv-dev-lgpl-*.7z' | Remove-Item -Force
        Copy-Item -LiteralPath $Archive -Destination $kept
    }

    if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Recurse -Force }
    if (Test-Path -LiteralPath $stampFile) { Remove-Item -LiteralPath $stampFile -Force }
    New-Item -ItemType Directory -Path $Output | Out-Null
    Copy-Item -LiteralPath $unpacked -Destination $dll
    Copy-Item -Path (Join-Path $notices 'LGPL-*.txt') -Destination $Output
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $Output 'GPL-3.txt')
    (Get-Content -LiteralPath (Join-Path $notices 'README.txt') -Raw).Replace('{url}', $Url).Replace('{sha256}', $Sha256) |
        Set-Content -LiteralPath (Join-Path $Output 'README.txt') -NoNewline
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}

[System.IO.File]::WriteAllText($stampFile, $stamp)
Write-Host "Wrote $dll ($([math]::Round((Get-Item -LiteralPath $dll).Length / 1MB, 1)) MB)"
