#Requires -Version 7.6

<#
.SYNOPSIS
    Loads a libmpv-2.dll and checks that it is the LGPL build with what the built-in player needs.

.DESCRIPTION
    Plays nothing and opens no window. The DLL stays loaded until the process ends, so run it in one of its own, as
    Test-Smoke.ps1 does. Prints what is wrong and exits with 1, or prints the version and exits with 0.
#>
param([Parameter(Mandatory)][string]$Dll)

$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Dll).Path
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Libmpv
{
    const string Dll = @"$path";
    [DllImport(Dll)] public static extern IntPtr mpv_create();
    [DllImport(Dll)] public static extern int mpv_initialize(IntPtr mpv);
    [DllImport(Dll)] public static extern void mpv_terminate_destroy(IntPtr mpv);
    [DllImport(Dll)] public static extern int mpv_set_option_string(IntPtr mpv,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll)] static extern IntPtr mpv_get_property_string(IntPtr mpv,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Dll)] static extern void mpv_free(IntPtr text);
    public static string Get(IntPtr mpv, string name)
    {
        var text = mpv_get_property_string(mpv, name);
        if (text == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUTF8(text); } finally { mpv_free(text); }
    }
}
"@

$missing = [Collections.Generic.List[string]]::new()
$mpv = [Libmpv]::mpv_create()
if ($mpv -eq [IntPtr]::Zero) { Write-Host 'libmpv created no player.'; exit 1 }
foreach ($option in 'config', 'terminal', 'ytdl', 'load-scripts') { $null = [Libmpv]::mpv_set_option_string($mpv, $option, 'no') }
foreach ($output in 'vo', 'ao') { $null = [Libmpv]::mpv_set_option_string($mpv, $output, 'null') }
$started = [Libmpv]::mpv_initialize($mpv)
if ($started -lt 0) { Write-Host "libmpv did not start (error $started)."; exit 1 }

if ([Libmpv]::Get($mpv, 'mpv-configuration') -notmatch '-Dgpl=false') { $missing.Add('It is a GPL build. ReelCabin ships the LGPL one.') }
if (-not [Libmpv]::Get($mpv, 'libass-version')) { $missing.Add('No libass, which draws subtitles.') }
$decoders = ([Libmpv]::Get($mpv, 'decoder-list') | ConvertFrom-Json).driver
foreach ($decoder in 'h264', 'hevc', 'vp9', 'libdav1d', 'aac', 'ac3', 'eac3', 'dca', 'truehd', 'flac', 'opus') {
    if ($decoder -notin $decoders) { $missing.Add("No $decoder decoder.") }
}
$protocols = [Libmpv]::Get($mpv, 'protocol-list') -split ','
foreach ($protocol in 'file', 'http') { if ($protocol -notin $protocols) { $missing.Add("No $protocol protocol.") } }
if ([Libmpv]::Get($mpv, 'demuxer-lavf-list') -notmatch '\bhls\b') { $missing.Add('No HLS.') }
$version = [Libmpv]::Get($mpv, 'mpv-version')
[Libmpv]::mpv_terminate_destroy($mpv)

if ($missing) { Write-Host "$version`n  $($missing -join "`n  ")"; exit 1 }
Write-Host "$version loads and has what the built-in player needs"
exit 0
