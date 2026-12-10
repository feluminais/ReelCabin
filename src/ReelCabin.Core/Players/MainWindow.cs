using System.Runtime.InteropServices;

namespace ReelCabin.Core.Players;

/// <summary>
/// The main window of a process: its first top-level window that is shown and has no owner, which is what
/// <see cref="System.Diagnostics.Process.MainWindowHandle"/> gives. The input indicators Windows adds to every
/// program on a desktop other than the user's own are passed over. There, the process class takes one of them for
/// the main window.
/// </summary>
internal static partial class MainWindow
{
    private const uint WM_CLOSE = 0x0010;
    private const uint GW_OWNER = 4;
    private const int GWL_STYLE = -16;
    private const int WS_DISABLED = 0x08000000;
    private const string IndicatorClassPrefix = "UAC";

    /// <summary>The window's handle. Zero when the process shows none.</summary>
    public static nint Of(int processId)
    {
        nint hwnd = 0;
        Span<ushort> name = stackalloc ushort[64];
        while ((hwnd = FindWindowExW(0, hwnd, null, null)) != 0)
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != (uint)processId || !IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != 0) continue;

            var length = GetClassNameW(hwnd, ref MemoryMarshal.GetReference(name), name.Length);
            if (!MemoryMarshal.Cast<ushort, char>(name[..length]).StartsWith(IndicatorClassPrefix, StringComparison.Ordinal)) return hwnd;
        }

        return 0;
    }

    /// <summary>
    /// Asks the window to close, as its close button does. False when there is none, or it is disabled because a
    /// dialog of the program is open.
    /// </summary>
    public static bool Close(int processId)
    {
        var hwnd = Of(processId);
        if (hwnd == 0 || (GetWindowLongW(hwnd, GWL_STYLE) & WS_DISABLED) != 0) return false;

        return PostMessageW(hwnd, WM_CLOSE, 0, 0);
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string? windowClass, string? title);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint relation);

    [LibraryImport("user32.dll")]
    private static partial int GetClassNameW(nint hwnd, ref ushort name, int capacity);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
