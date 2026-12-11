#Requires -Version 7.6

<#
.SYNOPSIS
  Runs the real-player tests on a Windows desktop of their own: no player window shows, none takes the focus, and no
  key you press reaches a player.
.DESCRIPTION
  The tests start real players from the lab folder (see tests/ReelCabin.Core.Tests/RealPlayers/PlayerLab.cs). This
  script builds the tests, creates a second desktop, runs them there and prints their output. Whatever a failed test
  leaves running ends with the script.

  Media Player, Movies & TV and Kodi from the Microsoft Store (kodi-store) cannot run there: Windows opens a store
  app on your own desktop. They are tested only with -StoreApps, or when -Only names one, and then everything in
  that run shows on screen. Such a run puts in a room only the players it names. The tests move a store app's
  window to a second monitor, when there is one, and give the focus back to the window that had it.
.PARAMETER Lab
  The lab folder. Default: the REELCABIN_PLAYER_LAB environment variable.
.PARAMETER Only
  Players or builds to test, as in REELCABIN_PLAYER_ONLY: vlc, vlc/3.0.24, or several.
.PARAMETER Class
  Test classes to run, without the namespace: PlayFlowTests, ControlFlowTests, FollowFlowTests, ProgressFlowTests,
  StreamFlowTests, RoomFlowTests. Default: all of them.
.PARAMETER StoreApps
  Tests Media Player, Movies & TV and Kodi from the Microsoft Store, on your own desktop.
.PARAMETER Visible
  Runs on your own desktop, to watch what a player does.
.EXAMPLE
  scripts/Test-RealPlayers.ps1 -Only kodi -Class PlayFlowTests
#>
param(
    [string]$Lab = $env:REELCABIN_PLAYER_LAB,
    [string[]]$Only = @(),
    [string[]]$Class = @(),
    [switch]$StoreApps,
    [switch]$Visible,
    [string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $Lab -or -not (Test-Path $Lab -PathType Container)) {
    throw 'No lab folder. Pass -Lab, or set REELCABIN_PLAYER_LAB to the folder with the player builds.'
}

$storeIds = 'media-player', 'movies-tv', 'kodi-store'
if ($StoreApps) { $Only = $storeIds }
$onDesktop = $Visible -or @($Only | Where-Object { $_ -in $storeIds }).Count -gt 0

$env:REELCABIN_PLAYER_LAB = (Resolve-Path $Lab).Path
$env:REELCABIN_PLAYER_ONLY = $Only -join ','
$env:ReelCabinNoShortcut = 'true'

$project = Join-Path $root 'tests\ReelCabin.Core.Tests'
dotnet build $project --configuration $Configuration --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$exe = Get-ChildItem (Join-Path $project "bin\$Configuration") -Filter 'ReelCabin.Core.Tests.exe' -Recurse |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $exe) { throw "ReelCabin.Core.Tests.exe was not built under $project\bin\$Configuration" }

# The test program's own switches: run directly, it does not take the ones of dotnet test.
$filters = if ($Class.Count -gt 0) { $Class | ForEach-Object { '-class', "*.$_" } } else { '-trait', 'Category=Players' }
$arguments = @($filters) + '-noColor', '-noLogo'

if ($onDesktop) {
    & $exe.FullName @arguments
    exit $LASTEXITCODE
}

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Runs one program on a desktop of its own, in a job that ends with this process, and copies its output here.
public static class OwnDesktop
{
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, GenericAll = 0x10000000;
    private const uint CreateSuspended = 0x4, CreateNoWindow = 0x08000000;
    private const int UseStdHandles = 0x100, ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size; public string Reserved; public string Desktop; public string Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size; public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit;
        public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic; public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr devmode, uint flags, uint access, IntPtr security);

    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SecurityAttributes security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInformation information);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr security, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, int size);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    public static int Run(string commandLine, string directory, string log)
    {
        IntPtr desktop = IntPtr.Zero, job = IntPtr.Zero, output = IntPtr.Zero, input = IntPtr.Zero;
        var started = new ProcessInformation();
        try
        {
            var name = "ReelCabinPlayers" + System.Diagnostics.Process.GetCurrentProcess().Id;
            desktop = Check(CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero), "CreateDesktop");

            var inherit = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = 1 };
            output = CheckFile(CreateFileW(log, GenericWrite, 3, ref inherit, 2, 0, IntPtr.Zero), log);
            input = CheckFile(CreateFileW("NUL", GenericRead, 3, ref inherit, 3, 0, IntPtr.Zero), "NUL");

            job = Check(CreateJobObjectW(IntPtr.Zero, null), "CreateJobObject");
            var limits = new ExtendedLimits();
            limits.Basic.LimitFlags = KillOnJobClose;
            if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(ExtendedLimits)))) throw new Win32Exception();

            var startup = new StartupInfo
            {
                Size = Marshal.SizeOf(typeof(StartupInfo)), Desktop = "WinSta0\\" + name, Flags = UseStdHandles,
                StdInput = input, StdOutput = output, StdError = output,
            };
            if (!CreateProcessW(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, CreateSuspended | CreateNoWindow,
                    IntPtr.Zero, directory, ref startup, out started))
            {
                throw new Win32Exception();
            }

            if (!AssignProcessToJobObject(job, started.Process)) throw new Win32Exception();
            ResumeThread(started.Thread);

            using (var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8))
            {
                var buffer = new char[8192];
                while (true)
                {
                    var exited = WaitForSingleObject(started.Process, 500) == 0;
                    int read;
                    while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) Console.Out.Write(buffer, 0, read);
                    Console.Out.Flush();
                    if (exited) break;
                }
            }

            int code;
            GetExitCodeProcess(started.Process, out code);
            return code;
        }
        finally
        {
            if (started.Thread != IntPtr.Zero) CloseHandle(started.Thread);
            if (started.Process != IntPtr.Zero) CloseHandle(started.Process);
            if (job != IntPtr.Zero) CloseHandle(job); // ends whatever still runs on the desktop
            if (output != IntPtr.Zero) CloseHandle(output);
            if (input != IntPtr.Zero) CloseHandle(input);
            if (desktop != IntPtr.Zero) CloseDesktop(desktop);
        }
    }

    private static IntPtr Check(IntPtr handle, string what)
    {
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), what + " failed");
        return handle;
    }

    private static IntPtr CheckFile(IntPtr handle, string what)
    {
        if (handle == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open " + what);
        return handle;
    }
}
'@

$log = Join-Path ([IO.Path]::GetTempPath()) "reelcabin-real-players-$PID.log"
$commandLine = '"' + $exe.FullName + '" ' + (($arguments | ForEach-Object { if ($_ -match '[\s*]') { '"' + $_ + '"' } else { $_ } }) -join ' ')
$code = [OwnDesktop]::Run($commandLine, $root, $log)
Write-Host "Output kept in $log"
exit $code
