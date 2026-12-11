#Requires -Version 7.6

<#
.SYNOPSIS
    Builds the small ffprobe.exe that ships with ReelCabin, in a Docker container.

.DESCRIPTION
    Runs scripts\ffprobe\build.sh in an ubuntu:24.04 container: it downloads the pinned FFmpeg release, checks its
    SHA-256 and cross-compiles an LGPL ffprobe with only what ReelCabin reads (containers, durations, tracks): under
    6 MB, against over 200 MB for a stock full build. Needs Docker Desktop running. Publish.ps1 calls this script, and
    it does nothing when the output already matches the pinned version and build script.

.PARAMETER Output
    Where ffprobe.exe, LICENSE.txt and README.txt go. Defaults to artifacts\ffprobe in the repository.

.PARAMETER Force
    Builds again even when the output is up to date.
#>
param(
    [string]$Output,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

# To move to a newer FFmpeg, change both lines: the hash is the SHA-256 of ffmpeg-<version>.tar.xz.
$FfmpegVersion = '9.1'
$FfmpegSha256 = '1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433'

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (-not $Output) { $Output = 'artifacts\ffprobe' }
if (-not [System.IO.Path]::IsPathRooted($Output)) { $Output = Join-Path $root $Output }
$Output = [System.IO.Path]::GetFullPath($Output)
$buildScript = Join-Path $PSScriptRoot 'ffprobe\build.sh'

# The stamp sits beside the output folder, so it never ships with it.
$stampFile = "$Output.stamp"
$stamp = "$FfmpegVersion $FfmpegSha256 $((Get-FileHash -LiteralPath $buildScript -Algorithm SHA256).Hash)"
$exe = Join-Path $Output 'ffprobe.exe'
if (-not $Force -and (Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $stampFile) -and
    (Get-Content -LiteralPath $stampFile -Raw).Trim() -eq $stamp) {
    Write-Host "ffprobe $FfmpegVersion is up to date in $Output"
    return
}

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Docker is not installed. Install Docker Desktop and start it.' }
docker info --format '{{.ServerVersion}}' *> $null
if ($LASTEXITCODE -ne 0) { throw 'Docker is not running. Start Docker Desktop and try again.' }

if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Recurse -Force }
if (Test-Path -LiteralPath $stampFile) { Remove-Item -LiteralPath $stampFile -Force }
New-Item -ItemType Directory -Force -Path $Output | Out-Null

docker run --rm -v "${PSScriptRoot}\ffprobe:/src:ro" -v "${Output}:/out" ubuntu:24.04 `
    bash /src/build.sh $FfmpegVersion $FfmpegSha256
if ($LASTEXITCODE -ne 0) { throw 'The ffprobe build failed.' }
foreach ($file in 'ffprobe.exe', 'LICENSE.txt', 'README.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $Output $file))) { throw "The ffprobe build left no $file." }
}

$banner = & $exe -hide_banner -version
if ($LASTEXITCODE -ne 0) { throw 'The built ffprobe.exe does not run.' }
Write-Host $banner[0]

[System.IO.File]::WriteAllText($stampFile, $stamp)
$megabytes = [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1)
Write-Host "Wrote $exe ($megabytes MB)"
