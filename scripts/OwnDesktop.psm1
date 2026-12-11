#Requires -Version 7.6

<#
.SYNOPSIS
  Runs a program on a Windows desktop of its own, where its windows never show on screen or take the focus.
.DESCRIPTION
  [ReelCabin.OwnDesktopApp]::Start starts the program suspended, puts it in a job that ends it when the job's last
  handle closes (Dispose, or this PowerShell process ending in any way), then lets it run. Its windows can then be
  listed, checked for a hung UI thread, saved as PNG and asked to close the way the title bar's close button does.
  Dispose ends whatever still runs and closes the desktop.

  Used by Test-Smoke.ps1, and by the local test-copy tooling that runs the app for screenshots.
#>

# System.Private.Windows.GdiPlus ships from .NET 10 on, the runtime of PowerShell 7.6.
$references = 'System.Drawing', 'System.Drawing.Common', 'System.Drawing.Primitives', 'System.Private.Windows.GdiPlus',
    'System.Private.Windows.Core', 'System.ComponentModel.Primitives', 'System.Threading.Thread', 'System.Collections',
    'System.Linq', 'Microsoft.Win32.Primitives'
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ReelCabin
{
    public sealed class AppWindow
    {
        public IntPtr Handle;
        public string Title;
        // In physical pixels. Dpi is the window's own, 96 at 100 %, for sizes the program set in its own units.
        public int Width, Height, Dpi;

        public override string ToString() { return "\"" + Title + "\" " + Width + "x" + Height; }
    }

    public sealed class Shot
    {
        public int Width, Height;

        // The most common colour as RRGGBB, and the share of pixels within 16 per channel of it.
        public string Dominant;
        public double FlatShare;

        public int Colours;
    }

    public sealed class OwnDesktopApp : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int Size; public string Reserved; public string Desktop; public string Title;
            public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public short ShowWindow, Reserved2Size; public IntPtr Reserved2, StdInput, StdOutput, StdError;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long A, B; public uint LimitFlags;
            public UIntPtr C, D; public uint E; public UIntPtr F; public uint G, H;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic; public ulong I1, I2, I3, I4, I5, I6; public UIntPtr M1, M2, M3, M4;
        }
        delegate bool EnumProc(IntPtr hwnd, IntPtr param);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktopW(string n, IntPtr d, IntPtr m, uint f, uint a, IntPtr s);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr d);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr d, EnumProc p, IntPtr param);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeoutW(
            IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(
            string n, uint a, uint s, ref SecurityAttributes sa, uint d, uint f, IntPtr t);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(
            string a, StringBuilder c, IntPtr ps, IntPtr ts, bool i, uint f, string e, string d, ref StartupInfo s,
            out ProcessInformation p);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr s, string n);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr j, int k, ref ExtendedLimits l, int s);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
        [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr j, uint code);
        [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr t);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr p, out int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr p, uint code);

        IntPtr _desktop, _job, _process, _output;

        public int Id { get; private set; }

        /// <param name="environment">
        /// Variables to set for the program on top of this process's own. A null value removes one.
        /// </param>
        /// <param name="outputLog">Where the program's stdout and stderr go. Null or empty leaves them alone.</param>
        public static OwnDesktopApp Start(string exe, string arguments, IDictionary environment, string outputLog)
        {
            var app = new OwnDesktopApp();
            try
            {
                app.Launch(exe, arguments, environment, outputLog);
                return app;
            }
            catch
            {
                app.Dispose();
                throw;
            }
        }

        void Launch(string exe, string arguments, IDictionary environment, string outputLog)
        {
            var name = "ReelCabinOwnDesktop" + Environment.ProcessId + "-" + Environment.TickCount64;
            _desktop = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
            if (_desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktop");
            _job = CreateJobObjectW(IntPtr.Zero, null);
            if (_job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject");
            var limits = new ExtendedLimits();
            limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(_job, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject");

            var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)), Desktop = "WinSta0\\" + name };
            // PowerShell passes $null for a string as "".
            var redirect = !string.IsNullOrEmpty(outputLog);
            if (redirect)
            {
                var inheritable = new SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = 1,
                };
                _output = CreateFileW(outputLog, 0x40000000, 3, ref inheritable, 2, 0, IntPtr.Zero);
                if (_output == new IntPtr(-1))
                {
                    _output = IntPtr.Zero;
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open " + outputLog);
                }
                startup.Flags = 0x100; // STARTF_USESTDHANDLES
                startup.StdOutput = _output;
                startup.StdError = _output;
            }

            // The program gets its own copy, so the caller's environment stays as it was.
            var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
                variables[(string)e.Key] = (string)e.Value;
            if (environment != null)
            {
                foreach (DictionaryEntry e in environment)
                {
                    if (e.Value == null) variables.Remove((string)e.Key);
                    else variables[(string)e.Key] = e.Value.ToString();
                }
            }
            var block = new StringBuilder();
            foreach (var pair in variables) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            block.Append('\0');

            var command = new StringBuilder("\"" + exe + "\"");
            if (!string.IsNullOrEmpty(arguments)) command.Append(' ').Append(arguments);
            ProcessInformation started;
            // Suspended until it is in the job, so nothing it starts can get out of the job first.
            const uint SuspendedUnicodeEnvironment = 0x4 | 0x400;
            if (!CreateProcessW(exe, command, IntPtr.Zero, IntPtr.Zero, redirect, SuspendedUnicodeEnvironment,
                    block.ToString(), Path.GetDirectoryName(exe), ref startup, out started))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess " + exe);
            _process = started.Process;
            Id = started.ProcessId;
            if (!AssignProcessToJobObject(_job, started.Process))
            {
                var error = Marshal.GetLastWin32Error();
                TerminateProcess(started.Process, 1);
                CloseHandle(started.Thread);
                throw new Win32Exception(error, "AssignProcessToJobObject");
            }
            ResumeThread(started.Thread);
            CloseHandle(started.Thread);
        }

        public bool HasExited { get { return WaitForSingleObject(_process, 0) == 0; } }

        /// <returns>True when the program has exited within the time.</returns>
        public bool WaitForExit(int milliseconds) { return WaitForSingleObject(_process, (uint)milliseconds) == 0; }

        public int ExitCode
        {
            get
            {
                int code;
                GetExitCodeProcess(_process, out code);
                return code;
            }
        }

        // A thread that already owns a window can't change desktops, so each call gets a new thread.
        T OnDesktop<T>(Func<T> work)
        {
            T result = default(T);
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (!SetThreadDesktop(_desktop))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadDesktop");
                    // Per-monitor aware (-4): GetWindowRect then gives physical pixels, the size PrintWindow paints,
                    // so a window on a display above 100 % is captured whole instead of cropped to its top-left part.
                    SetThreadDpiAwarenessContext(new IntPtr(-4));
                    result = work();
                }
                catch (Exception e)
                {
                    error = e;
                }
            }) { IsBackground = true };
            thread.Start();
            if (!thread.Join(15000)) throw new TimeoutException("A call on the program's desktop took over 15 s.");
            if (error != null) throw error;
            return result;
        }

        /// <summary>The program's visible windows of at least 100x100: no tooltips, no tray icon window.</summary>
        public AppWindow[] Windows()
        {
            return OnDesktop(() =>
            {
                var found = new List<AppWindow>();
                EnumDesktopWindows(_desktop, (h, p) =>
                {
                    int owner;
                    GetWindowThreadProcessId(h, out owner);
                    Rect r;
                    GetWindowRect(h, out r);
                    if (owner == Id && IsWindowVisible(h) && r.Right - r.Left >= 100 && r.Bottom - r.Top >= 100)
                    {
                        var title = new StringBuilder(256);
                        GetWindowTextW(h, title, 256);
                        found.Add(new AppWindow
                        {
                            Handle = h, Title = title.ToString(), Width = r.Right - r.Left, Height = r.Bottom - r.Top,
                            Dpi = (int)GetDpiForWindow(h),
                        });
                    }
                    return true;
                }, IntPtr.Zero);
                return found.ToArray();
            });
        }

        /// <returns>False when the window's thread takes no message within the time: the program hangs.</returns>
        public bool Responds(AppWindow window, int milliseconds)
        {
            return OnDesktop(() =>
            {
                IntPtr ignored;
                const uint WmNull = 0, AbortIfHung = 0x2;
                return SendMessageTimeoutW(window.Handle, WmNull, IntPtr.Zero, IntPtr.Zero, AbortIfHung,
                    (uint)milliseconds, out ignored) != IntPtr.Zero;
            });
        }

        /// <summary>Saves the window as a PNG and measures how flat it is.</summary>
        public Shot Capture(AppWindow window, string path)
        {
            return OnDesktop(() =>
            {
                Rect rc;
                GetWindowRect(window.Handle, out rc);
                using (var bmp = new Bitmap(rc.Right - rc.Left, rc.Bottom - rc.Top, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        var dc = g.GetHdc();
                        PrintWindow(window.Handle, dc, 2 /* PW_RENDERFULLCONTENT */);
                        g.ReleaseHdc(dc);
                    }
                    bmp.Save(path, ImageFormat.Png);
                    return Measure(bmp);
                }
            });
        }

        static Shot Measure(Bitmap bmp)
        {
            var area = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new int[bmp.Width * bmp.Height];
            try
            {
                for (int y = 0; y < bmp.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * bmp.Width, bmp.Width);
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            var counts = new Dictionary<int, int>();
            foreach (var p in pixels)
            {
                int n;
                counts.TryGetValue(p & 0xFFFFFF, out n);
                counts[p & 0xFFFFFF] = n + 1;
            }
            var top = counts.OrderByDescending(kv => kv.Value).First().Key;
            int near = 0;
            foreach (var p in pixels)
            {
                int dr = Math.Abs(((p >> 16) & 0xFF) - ((top >> 16) & 0xFF));
                int dg = Math.Abs(((p >> 8) & 0xFF) - ((top >> 8) & 0xFF));
                int db = Math.Abs((p & 0xFF) - (top & 0xFF));
                if (Math.Max(dr, Math.Max(dg, db)) <= 16) near++;
            }
            return new Shot
            {
                Width = bmp.Width, Height = bmp.Height, Dominant = top.ToString("X6"),
                FlatShare = (double)near / pixels.Length, Colours = counts.Count,
            };
        }

        /// <summary>Sends WM_CLOSE, as the title bar's close button does, so the program takes its own way out.
        /// </summary>
        public void Close(AppWindow window)
        {
            OnDesktop(() => PostMessageW(window.Handle, 0x10 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero));
        }

        /// <summary>Ends the program and everything it started.</summary>
        public void Kill()
        {
            if (_job != IntPtr.Zero) TerminateJobObject(_job, 1);
            if (_process != IntPtr.Zero) WaitForSingleObject(_process, 5000);
        }

        public void Dispose()
        {
            Kill();
            if (_process != IntPtr.Zero) { CloseHandle(_process); _process = IntPtr.Zero; }
            if (_job != IntPtr.Zero) { CloseHandle(_job); _job = IntPtr.Zero; }
            if (_output != IntPtr.Zero) { CloseHandle(_output); _output = IntPtr.Zero; }
            if (_desktop != IntPtr.Zero) { CloseDesktop(_desktop); _desktop = IntPtr.Zero; }
        }
    }
}
'@
