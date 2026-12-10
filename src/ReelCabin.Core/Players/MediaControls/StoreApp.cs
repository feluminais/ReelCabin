using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ReelCabin.Core.Players.MediaControls;

/// <summary>
/// A player from the Microsoft Store. It has no exe to start with switches: Windows starts it by its app id. The ones in
/// <see cref="All"/> have no interface of their own, and ReelCabin opens files in them and talks to them through
/// Windows media controls. <see cref="Kodi"/> is driven as the Kodi from kodi.tv is.
/// </summary>
/// <param name="Id">The player id, as in <see cref="PlayerInfo.Id"/>.</param>
/// <param name="AppId">The app user model id: what Windows activates and what names the app's media controls.</param>
/// <param name="ProcessName">The name of the app's process.</param>
public sealed record StoreApp(string Id, string Name, string AppId, string ProcessName)
{
    public static readonly StoreApp MediaPlayer =
        new("media-player", "Media Player", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.Media.Player");

    public static readonly StoreApp MoviesAndTv =
        new("movies-tv", "Movies & TV", "Microsoft.ZuneVideo_8wekyb3d8bbwe!Microsoft.ZuneVideo", "Video.UI");

    public static readonly StoreApp Kodi =
        new(PlayerDetector.KodiId, "Kodi", "XBMCFoundation.Kodi_4n2hpmxwrvr6p!Kodi", "kodi");

    /// <summary>The store apps driven through Windows media controls.</summary>
    public static IReadOnlyList<StoreApp> All { get; } = [MediaPlayer, MoviesAndTv];

    private const string AppsFolder = @"shell:AppsFolder\";

    /// <summary>The package family: the part of <see cref="AppId"/> before the <c>!</c>.</summary>
    public string Family => AppId[..AppId.IndexOf('!', StringComparison.Ordinal)];

    /// <summary>What stands in for an exe path: the app's place in the shell's Applications folder.</summary>
    public string ShellPath => AppsFolder + AppId;

    public static StoreApp? ById(string playerId) => All.FirstOrDefault(app => app.Id == playerId);

    /// <summary>The app id in a <see cref="ShellPath"/>. Null for any other path.</summary>
    public static string? AppIdOf(string path) =>
        path.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase) && path.Length > AppsFolder.Length ? path[AppsFolder.Length..] : null;
}

/// <summary>What a session needs from Windows to run a <see cref="StoreApp"/>.</summary>
public interface IStoreAppHost
{
    /// <summary>Whether the app is installed for this user.</summary>
    bool IsInstalled(StoreApp app);

    /// <summary>
    /// Whether the app has a window, shown or minimized. A process alone does not count: Windows keeps a store app's
    /// process around, suspended, with no window.
    /// </summary>
    bool IsRunning(StoreApp app);

    /// <summary>
    /// Opens a file in the app, starting it when it is not open, and gives back the app's process. Throws
    /// <see cref="InvalidOperationException"/> when Windows cannot do it.
    /// </summary>
    IPlayerProcess OpenFile(StoreApp app, string path);
}

/// <summary>The real <see cref="IStoreAppHost"/>.</summary>
public sealed partial class StoreAppHost : IStoreAppHost
{
    private static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid ShellItemArrayId = new("b63ea76d-1f85-456f-a19c-48159efa858b");
    private static readonly Guid ActivationManagerId = new("45ba127d-10a8-46ea-8ab7-56ea9078943c");

    public static StoreAppHost Instance { get; } = new();

    // A package the user has installed keeps its data in a folder named after its family.
    public bool IsInstalled(StoreApp app) =>
        Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", app.Family));

    public bool IsRunning(StoreApp app)
    {
        try
        {
            var open = false;
            foreach (var process in Process.GetProcessesByName(app.ProcessName))
            {
                using (process) open |= StoreAppProcess.HasWindow(process.Id);
            }

            return open;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts the app by its app id, or brings it up when it is open, and gives back its process. Throws
    /// <see cref="InvalidOperationException"/> when Windows cannot do it.
    /// </summary>
    public static Process Start(string appId)
    {
        try
        {
            Marshal.ThrowExceptionForHR(Activation().ActivateApplication(appId, null, 0, out var processId));
            return Process.GetProcessById((int)processId);
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException)
        {
            throw new InvalidOperationException(e.Message, e);
        }
    }

    public IPlayerProcess OpenFile(StoreApp app, string path)
    {
        nint item = 0;
        nint items = 0;
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, ShellItemId, out item));
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromShellItem(item, ShellItemArrayId, out items));

            Marshal.ThrowExceptionForHR(Activation().ActivateForFile(app.AppId, items, "open", out var processId));
            return new StoreAppProcess(Process.GetProcessById((int)processId));
        }
        catch (Exception e) when (e is COMException or ArgumentException or FileNotFoundException or DirectoryNotFoundException or InvalidCastException)
        {
            throw new InvalidOperationException(e.Message, e);
        }
        finally
        {
            if (items != 0) Marshal.Release(items);
            if (item != 0) Marshal.Release(item);
        }
    }

    private static IApplicationActivationManager Activation() =>
        (IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ActivationManagerId, throwOnError: true)!)!;

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId, out nint item);

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateShellItemArrayFromShellItem(nint item, in Guid interfaceId, out nint items);

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);

        [PreserveSig]
        int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appId, nint items, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
    }
}

/// <summary>
/// The process of a store app. Its window belongs to Windows' frame host, so closing it means finding the frame that
/// shows this process and closing that.
/// </summary>
public sealed partial class StoreAppProcess : IPlayerProcess
{
    private const uint WM_CLOSE = 0x0010;
    private const string FrameClass = "ApplicationFrameWindow";
    private const string CoreClass = "Windows.UI.Core.CoreWindow";

    private readonly Process _process;

    public StoreAppProcess(Process process)
    {
        _process = process;
        Exited = process.WaitForExitAsync();
    }

    public int Id => _process.Id;

    public Task Exited { get; }

    public bool HasExited => _process.HasExited;

    public int ExitCode => _process.ExitCode;

    /// <summary>
    /// Whether the process has a window. Its window sits inside a frame while it is shown. Once minimized it stands
    /// alone, hidden by Windows.
    /// </summary>
    public static bool HasWindow(int processId)
    {
        if (Frames(processId).Count > 0) return true;

        nint core = 0;
        while ((core = FindWindowExW(0, core, CoreClass, null)) != 0)
        {
            GetWindowThreadProcessId(core, out var owner);
            if (owner == (uint)processId) return true;
        }

        return false;
    }

    public void CloseMainWindow()
    {
        foreach (var frame in Frames(_process.Id)) PostMessageW(frame, WM_CLOSE, 0, 0);
    }

    // The frames that show a window of the process.
    private static List<nint> Frames(int processId)
    {
        var frames = new List<nint>();
        nint frame = 0;
        while ((frame = FindWindowExW(0, frame, FrameClass, null)) != 0)
        {
            var core = FindWindowExW(frame, 0, CoreClass, null);
            if (core == 0) continue;

            GetWindowThreadProcessId(core, out var owner);
            if (owner == (uint)processId) frames.Add(frame);
        }

        return frames;
    }

    public void Kill()
    {
        try
        {
            _process.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It exited in the meantime, or is already on its way out.
        }
    }

    public void Dispose() => _process.Dispose();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string windowClass, string? title);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
