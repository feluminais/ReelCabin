using System.Diagnostics;
using System.Runtime.InteropServices;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MediaControls;

namespace ReelCabin.Core.Tests.RealPlayers;

/// <summary>
/// Keeps a store app out of the way while a test uses it. Windows opens such an app on the desktop in use and gives
/// it the focus. This moves its window to a monitor other than the main one, when there is one, and gives the focus
/// back to the window that had it. Both happen a moment after the window shows, which is as early as it can be told
/// whose window it is. The window is a frame of Windows' for Media Player and Movies & TV, and the app's own for
/// Kodi.
/// </summary>
internal sealed class OutOfTheWay : IDisposable
{
    private const string FrameClass = "ApplicationFrameWindow";
    private const string CoreClass = "Windows.UI.Core.CoreWindow";
    private const int Margin = 80;
    private const uint MONITORINFOF_PRIMARY = 1, MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private const int SW_SHOWNOACTIVATE = 4;

    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(20);

    private readonly StoreApp _app;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;

    public OutOfTheWay(StoreApp app)
    {
        _app = app;
        _thread = new Thread(Run) { IsBackground = true, Name = $"Out of the way: {app.Name}" };
        _thread.Start();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join();
        _stop.Dispose();
    }

    private void Run()
    {
        // Focus can be handed on only by a thread that takes window messages.
        PeekMessageW(out _, 0, 0, 0, 0);

        nint other = 0;
        while (!_stop.Token.WaitHandle.WaitOne(Look))
        {
            var windows = AppWindows();
            foreach (var window in windows) MoveAside(window);

            var front = GetForegroundWindow();
            if (windows.Contains(front))
            {
                if (other != 0 && IsWindow(other)) GiveFocus(other, front);
            }
            else if (front != 0 && !IsUnclaimedFrame(front))
            {
                other = front;
            }
        }
    }

    // The frames that show a window of the app, and the app's own main windows.
    private List<nint> AppWindows()
    {
        var pids = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName(_app.ProcessName))
        {
            using (process) pids.Add((uint)process.Id);
        }

        var frames = new List<nint>();
        if (pids.Count == 0) return frames;

        nint frame = 0;
        while ((frame = FindWindowExW(0, frame, FrameClass, null)) != 0)
        {
            var core = FindWindowExW(frame, 0, CoreClass, null);
            if (core == 0) continue;

            if (GetWindowThreadProcessId(core, out var owner) != 0 && pids.Contains(owner)) frames.Add(frame);
        }

        foreach (var pid in pids)
        {
            if (MainWindow.Of((int)pid) is var own and not 0) frames.Add(own);
        }

        return frames;
    }

    // A frame whose app has not moved in yet: it may be this app's, so it is not a window to give the focus back to.
    private static bool IsUnclaimedFrame(nint window)
    {
        var name = new char[64];
        var length = GetClassNameW(window, name, name.Length);
        return name.AsSpan(0, length).SequenceEqual(FrameClass) && FindWindowExW(window, 0, CoreClass, null) == 0;
    }

    private static void MoveAside(nint window)
    {
        if (IsIconic(window)) return;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), ref info) || (info.Flags & MONITORINFOF_PRIMARY) == 0) return;
        if (SecondMonitor() is not { } work) return;

        // A maximized window does not move. Shown at its own size, it does.
        if (IsZoomed(window)) ShowWindow(window, SW_SHOWNOACTIVATE);
        SetWindowPos(window, 0, work.Left + Margin, work.Top + Margin, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // The work area of the first monitor that is not the main one.
    private static Rect? SecondMonitor()
    {
        Rect? found = null;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info) || (info.Flags & MONITORINFOF_PRIMARY) != 0) return true;

            found = info.Work;
            return false;
        }, 0);
        return found;
    }

    // Windows lets a program hand the focus on only from the thread that has it, so this thread joins that one first.
    private static void GiveFocus(nint to, nint from)
    {
        var holder = GetWindowThreadProcessId(from, out _);
        var me = GetCurrentThreadId();
        var joined = AttachThreadInput(me, holder, true);
        SetForegroundWindow(to);
        if (joined) AttachThreadInput(me, holder, false);
    }

    private delegate bool MonitorProc(nint monitor, nint dc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string? windowClass, string? title);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, [Out] char[] name, int capacity);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint thread, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int how);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc each, nint data);
}
