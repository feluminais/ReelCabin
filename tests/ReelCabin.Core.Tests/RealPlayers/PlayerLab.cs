using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.Kodi;
using ReelCabin.Core.Players.MediaControls;
using Windows.Management.Deployment;

namespace ReelCabin.Core.Tests.RealPlayers;

/// <summary>
/// The folder of portable player builds that the real-player tests run on. Its path is in
/// <c>REELCABIN_PLAYER_LAB</c>. Without it every test here is skipped, so an ordinary test run starts no player.
/// <code>
/// &lt;lab&gt;\video.mkv                 a video of 60 seconds
/// &lt;lab&gt;\&lt;player id&gt;\&lt;version&gt;\   the unpacked build, its exe anywhere below
/// </code>
/// Player ids are mpc-hc, mpc-be, mpv, mpv.net, vlc, potplayer and kodi. Several versions of one player sit side by side and each is tested.
/// <c>REELCABIN_PLAYER_ONLY</c> narrows a run to one player (<c>vlc</c>), one build (<c>vlc/3.0.24</c>) or several,
/// separated by commas.
/// <para>
/// The Microsoft Store players (media-player, movies-tv, and kodi-store for Kodi from the Store) have no build to
/// unpack: the ones installed on this PC are tested as they are, with the settings and the list of recent files the
/// PC's user has. They are tested only when <c>REELCABIN_PLAYER_ONLY</c> names them, and such a run pairs in a room
/// only the players it names.
/// </para>
/// <code>
/// dotnet test --project tests/ReelCabin.Core.Tests -- --filter-trait "Category=Players"
/// </code>
/// Run like this, the player windows show up on screen. <c>scripts/Test-RealPlayers.ps1</c> runs the tests on a
/// desktop of their own, where nothing shows.
/// </summary>
public static class PlayerLab
{
    public const string RootVariable = "REELCABIN_PLAYER_LAB";
    public const string OnlyVariable = "REELCABIN_PLAYER_ONLY";
    public const string Category = "Players";
    public const string Collection = "Real players";

    /// <summary>The length of <c>video.mkv</c>.</summary>
    public static readonly TimeSpan VideoLength = TimeSpan.FromSeconds(60);

    private static readonly (string Id, string Name, string Exe)[] Known =
    [
        ("mpc-hc", "MPC-HC", "mpc-hc64.exe"),
        ("mpc-be", "MPC-BE", "mpc-be64.exe"),
        ("mpv", "mpv", "mpv.exe"),
        ("mpv.net", "mpv.net", "mpvnet.exe"),
        ("vlc", "VLC", "vlc.exe"),
        ("potplayer", "PotPlayer", "PotPlayerMini64.exe"),
        ("kodi", "Kodi", "kodi.exe"),
    ];

    /// <summary>The lab name of Kodi from the Microsoft Store, to tell it from the lab's Kodi builds.</summary>
    public const string StoreKodi = "kodi-store";

    private static readonly string[] RunsOnce = ["kodi", StoreKodi, .. StoreApp.All.Select(app => app.Id)];

    // These say that they play or pause as it happens. The others say it when their session asks: PotPlayer and
    // Media Player and Movies & TV every half second, VLC every five.
    private static readonly string[] SaysWhenItPlays = ["mpc-hc", "mpc-be", "mpv", "mpv.net", "kodi", StoreKodi];

    /// <summary>One row per build in the lab. A single empty row, which <see cref="Open"/> skips, when there is none.</summary>
    public static TheoryData<string, string> Copies()
    {
        var rows = new TheoryData<string, string>();
        foreach (var (id, version) in Builds()) rows.Add(id, version);
        if (rows.Count == 0) rows.Add("", "");
        return rows;
    }

    /// <summary>
    /// Every two builds that can share a room on one PC, a build with itself included. Kodi and the Microsoft Store
    /// players run once per PC, so each is paired only with other players. Every Kodi listens on one port, so no two
    /// Kodis are paired.
    /// </summary>
    public static TheoryData<string, string, string, string> Pairs()
    {
        var builds = Builds();
        var all = AllBuilds();

        // A store app opens on the desktop in use, and with it so does every player of that run. Such a run keeps
        // to the builds it names.
        var namedOnly = builds.Any(b => FromTheStore(b.Id));
        var rows = new TheoryData<string, string, string, string>();
        for (var i = 0; i < all.Count; i++)
        {
            for (var j = i; j < all.Count; j++)
            {
                if (OnePerPc(all[i].Id) == OnePerPc(all[j].Id) && RunsOnce.Contains(all[i].Id)) continue;
                var (first, second) = (builds.Contains(all[i]), builds.Contains(all[j]));
                if (namedOnly ? first && second : first || second) rows.Add(all[i].Id, all[i].Version, all[j].Id, all[j].Version);
            }
        }

        if (rows.Count == 0) rows.Add("", "", "", "");
        return rows;
    }

    /// <summary>
    /// One room for each build that says by itself when it plays or pauses, with that build as the guest. The host is
    /// the same build, or the first other one for a build that runs once per PC.
    /// </summary>
    public static TheoryData<string, string, string, string> RoomsWithAGuestThatSaysWhenItPlays()
    {
        var builds = Builds();
        var hosts = builds.Any(b => FromTheStore(b.Id)) ? builds : AllBuilds();
        var rows = new TheoryData<string, string, string, string>();
        foreach (var guest in builds.Where(b => SaysWhenItPlays.Contains(b.Id)))
        {
            foreach (var host in RunsOnce.Contains(guest.Id) ? hosts.Where(b => !RunsOnce.Contains(b.Id)).Take(1) : [guest])
            {
                rows.Add(host.Id, host.Version, guest.Id, guest.Version);
            }
        }

        if (rows.Count == 0) rows.Add("", "", "", "");
        return rows;
    }

    /// <summary>
    /// The build to test, with fresh settings of its own. Skips the test when the lab is not set up. Fails it when the
    /// lab is there and this build is broken.
    /// </summary>
    public static LabCopy Open(string id, string version)
    {
        Assert.SkipWhen(id.Length == 0, $"{RootVariable} is not set to a folder with player builds");

        var root = Root()!;
        var video = Path.Combine(root, "video.mkv");
        Assert.True(File.Exists(video), $"{video} is missing");

        if (id == StoreKodi)
        {
            Assert.False(AnyRunning(StoreApp.Kodi.ProcessName), "A Kodi is open; close it first");
            return new LabCopy(id, version, new PlayerInfo(PlayerDetector.KodiId, "Kodi", StoreApp.Kodi.ShellPath, TracksProgress: true), video)
            {
                PackagedExe = Path.Combine(InstalledFolder(StoreApp.Kodi)!, "Kodi.exe"),
            };
        }

        if (StoreApp.ById(id) is { } app)
        {
            Assert.False(StoreAppHost.Instance.IsRunning(app), $"{app.Name} is open; close it first");

            // Windows keeps a store app's process around with no window. Such a process is not the test's to end.
            var kept = new HashSet<int>();
            foreach (var process in Process.GetProcessesByName(app.ProcessName))
            {
                using (process) kept.Add(process.Id);
            }

            return new LabCopy(id, version, new PlayerInfo(id, app.Name, app.ShellPath, TracksProgress: true), video) { Kept = kept };
        }

        var known = Known.Single(k => k.Id == id);
        var folder = Path.Combine(root, id, version);
        var exe = Directory.EnumerateFiles(folder, known.Exe, SearchOption.AllDirectories).FirstOrDefault();
        Assert.True(exe is not null, $"No {known.Exe} under {folder}");

        var copy = new LabCopy(id, version, new PlayerInfo(id, known.Name, exe!, TracksProgress: true), video);
        Assert.True(copy.Running().Count == 0, $"{exe} is running already; close it first");

        // Kodi answers on one port and PotPlayer is found by its window, whichever copy it is: one the PC's user has
        // open would be driven in the lab's place.
        if (id is PlayerDetector.KodiId or PlayerDetector.PotPlayerId)
        {
            Assert.False(AnyRunning(Path.GetFileNameWithoutExtension(known.Exe)), $"A {known.Name} is open; close it first");
        }

        copy.ResetSettings();
        return copy;
    }

    /// <summary>A port nothing listens on right now.</summary>
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static bool AnyRunning(string processName)
    {
        var found = Process.GetProcessesByName(processName);
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    // A store app opens on the desktop in use, whichever desktop the test runs on.
    private static bool FromTheStore(string id) => id == StoreKodi || StoreApp.ById(id) is not null;

    // Builds of one player, of which a PC runs one at a time, have the same answer.
    private static string OnePerPc(string id) => id == StoreKodi ? PlayerDetector.KodiId : id;

    private static string? Root() =>
        Environment.GetEnvironmentVariable(RootVariable) is { Length: > 0 } root && Directory.Exists(root) ? root : null;

    // The builds this run tests.
    private static List<(string Id, string Version)> Builds()
    {
        var only = Only();
        return AllBuilds().Where(b => only.Length == 0 || only.Contains(b.Id) || only.Contains($"{b.Id}/{b.Version}")).ToList();
    }

    private static string[] Only() =>
        (Environment.GetEnvironmentVariable(OnlyVariable) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => name.Replace('\\', '/').Trim('/'))
            .ToArray();

    // Every build a tested one can share a room with: the lab's, and the store apps the run names.
    private static List<(string Id, string Version)> AllBuilds()
    {
        var builds = new List<(string, string)>();
        if (Root() is not { } root) return builds;

        foreach (var known in Known)
        {
            var folder = Path.Combine(root, known.Id);
            if (!Directory.Exists(folder)) continue;
            builds.AddRange(Directory.EnumerateDirectories(folder).Order(StringComparer.OrdinalIgnoreCase).Select(v => (known.Id, Path.GetFileName(v))));
        }

        var only = Only();
        foreach (var app in StoreApp.All)
        {
            if (only.Contains(app.Id) && InstalledVersion(app) is { } version) builds.Add((app.Id, version));
        }

        if (only.Contains(StoreKodi) && InstalledVersion(StoreApp.Kodi) is { } kodi) builds.Add((StoreKodi, kodi));

        return builds;
    }

    // The version of the app's package for this user. Null when it is not installed.
    private static string? InstalledVersion(StoreApp app) =>
        Package(app)?.Id.Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : null;

    // The folder the app's package is installed in. Null when it is not installed.
    private static string? InstalledFolder(StoreApp app) => Package(app)?.InstalledLocation.Path;

    private static Windows.ApplicationModel.Package? Package(StoreApp app)
    {
        try
        {
            return new PackageManager().FindPackagesForUser(string.Empty, app.Family).FirstOrDefault();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>One player build in the lab.</summary>
/// <param name="Player">What the app would have detected, pointing at the lab's exe.</param>
/// <param name="Video">The lab's video.</param>
public sealed record LabCopy(string Id, string Version, PlayerInfo Player, string Video)
{
    private string Folder => Path.GetDirectoryName(Player.ExePath)!;

    private StoreApp? App => StoreApp.ById(Id);

    /// <summary>The store app this build is. Null for a build from the lab folder.</summary>
    public StoreApp? Packaged => App ?? (Id == PlayerLab.StoreKodi ? StoreApp.Kodi : null);

    /// <summary>For Kodi from the Store: its exe in the package's folder, which tells its process from a lab Kodi's.</summary>
    public string? PackagedExe { get; init; }

    /// <summary>For a store app: the processes of it that were there, without a window, before the test opened it.</summary>
    public IReadOnlySet<int> Kept { get; init; } = new HashSet<int>();

    /// <summary>
    /// Writes the build's settings anew, in the place that makes it leave the PC's own player settings alone: an ini
    /// beside the exe for MPC-HC, MPC-BE and PotPlayer, <c>portable_config</c> for mpv and mpv.net, <c>portable</c> for VLC,
    /// <c>portable_data</c> for Kodi. Every test starts from the player's defaults, with update checks and first-run
    /// questions off. A Microsoft Store player has no settings to write: <see cref="PlayerLab.Open"/> never calls this for one.
    /// </summary>
    /// <param name="webPort">For MPC-HC and MPC-BE: turns the web interface on at this port, for localhost only.</param>
    public void ResetSettings(int? webPort = null)
    {
        switch (Id)
        {
            case "mpc-hc":
                File.WriteAllLines(Path.Combine(Folder, "mpc-hc64.ini"),
                [
                    "[Settings]",
                    "UpdaterAutoCheck=0",
                    $"EnableWebServer={(webPort is null ? 0 : 1)}",
                    $"WebServerPort={webPort ?? 13579}",
                    "WebServerLocalhostOnly=1",
                ]);
                break;
            case "mpc-be":
                File.WriteAllLines(Path.Combine(Folder, "mpc-be64.ini"),
                [
                    "[Settings\\Updater]",
                    "UpdaterAutoCheck=0",
                    "[WebServer]",
                    $"EnableWebServer={(webPort is null ? 0 : 1)}",
                    $"Port={webPort ?? 13579}",
                    "LocalhostOnly=1",
                ]);
                break;
            case "mpv" or "mpv.net":
                var mpvConfig = Directory.CreateDirectory(Path.Combine(Folder, "portable_config")).FullName;
                File.WriteAllLines(Path.Combine(mpvConfig, "mpv.conf"),
                [
                    "# Nothing on the test console, and no keys: a key typed while the window has the focus must not reach it.",
                    "terminal=no",
                    "input-default-bindings=no",
                    "focus-on=never",
                ]);
                break;
            case "vlc":
                var vlcConfig = Directory.CreateDirectory(Path.Combine(Folder, "portable")).FullName;
                File.WriteAllLines(Path.Combine(vlcConfig, "vlcrc"),
                [
                    "[qt]",
                    "qt-privacy-ask=0",
                    "qt-updates-notif=0",
                    "[core]",
                    "metadata-network-access=0",
                ]);
                break;
            case "potplayer":
                // A settings file beside the exe, with something in it, is what PotPlayer uses in place of the registry.
                File.WriteAllText(
                    Path.Combine(Folder, Path.GetFileNameWithoutExtension(Player.ExePath) + ".ini"),
                    "[Settings]\r\nCheckAutoUpdate=0\r\n",
                    System.Text.Encoding.Unicode);
                break;
            case "kodi":
                // The folder is what makes a session start this Kodi in portable mode. Kodi fills the rest in. A window
                // in place of its full screen leaves the desktop in reach while the tests run.
                var kodiData = Path.Combine(Folder, "portable_data");
                if (Directory.Exists(kodiData)) Directory.Delete(kodiData, recursive: true);
                File.WriteAllLines(Path.Combine(Directory.CreateDirectory(Path.Combine(kodiData, "userdata")).FullName, "guisettings.xml"),
                [
                    "<settings version=\"2\">",
                    "    <setting id=\"videoscreen.screenmode\">WINDOW</setting>",
                    "    <setting id=\"window.width\">960</setting>",
                    "    <setting id=\"window.height\">540</setting>",
                    "    <setting id=\"general.addonupdates\">2</setting>",
                    "</settings>",
                ]);
                break;
            default:
                throw new InvalidOperationException($"No settings are known for {Id}");
        }
    }

    /// <summary>Starts the build the way a viewer would, without the app. Disposing the result ends it.</summary>
    public LabProcess StartAlone(params string[] arguments)
    {
        if (Id == PlayerLab.StoreKodi)
        {
            // Windows hands Kodi from the Store no file: the viewer starts it and picks the file in it.
            var kodi = StoreAppHost.Start(StoreApp.Kodi.AppId);
            OpenInKodiAsync(arguments.Single()).GetAwaiter().GetResult();
            return new LabProcess(kodi);
        }

        if (App is { } app)
        {
            // Windows opens the file in the app, as a double click on the file does.
            using var opened = StoreAppHost.Instance.OpenFile(app, arguments.Single());
            return new LabProcess(Process.GetProcessById(opened.Id));
        }

        var startInfo = new ProcessStartInfo(Player.ExePath) { UseShellExecute = false };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        return new LabProcess(Process.Start(startInfo) ?? throw new InvalidOperationException($"{Player.ExePath} did not start"));
    }

    private static async Task OpenInKodiAsync(string file)
    {
        var ct = TestContext.Current.CancellationToken;
        var waited = Stopwatch.StartNew();
        IKodiLink? link;
        while ((link = await KodiLink.ConnectAsync(KodiRpc.DefaultPort, ct)) is null)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromMinutes(1), "Kodi did not answer on its port within a minute");
            await Task.Delay(200, ct);
        }

        await using (link) await link.CallAsync(KodiRpc.Open, KodiRpc.OpenParams(file, null), ct);
    }

    /// <summary>
    /// The running processes of this build's exe. For a store app, the ones the test opened. The caller disposes them.
    /// </summary>
    public List<Process> Running()
    {
        var found = new List<Process>();
        if (App is { } app)
        {
            // A process Windows had kept counts once it shows a window: the test's file was opened in it.
            foreach (var process in Process.GetProcessesByName(app.ProcessName))
            {
                if (!Kept.Contains(process.Id) || StoreAppProcess.HasWindow(process.Id)) found.Add(process);
                else process.Dispose();
            }

            return found;
        }

        var exe = PackagedExe ?? Player.ExePath;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            if (IsThisBuild(process, exe)) found.Add(process);
            else process.Dispose();
        }

        return found;
    }

    /// <summary>
    /// Closes every window of the build, as a viewer pressing the close button would. A player that has only just
    /// started is given time to show its window first.
    /// </summary>
    public async Task CloseWindowsAsync()
    {
        foreach (var process in Running())
        {
            if (App is not null)
            {
                // A store app's window belongs to Windows' frame host.
                using var storeProcess = new StoreAppProcess(process);
                storeProcess.CloseMainWindow();
                continue;
            }

            using (process)
            {
                var waited = Stopwatch.StartNew();
                while (MainWindow.Of(process.Id) == 0 && !process.HasExited && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(100, TestContext.Current.CancellationToken);
                }

                Assert.True(process.HasExited || MainWindow.Close(process.Id), $"{Player.Name} has no window to close");
            }
        }
    }

    /// <summary>Ends whatever a failed test left running, so the next test starts clean.</summary>
    public void KillLeftovers()
    {
        foreach (var process in Running())
        {
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It left by itself.
                }
            }
        }
    }

    private static bool IsThisBuild(Process process, string exe)
    {
        try
        {
            return string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // gone, or another user's
        }
    }
}

/// <summary>A player the test started by itself. Disposing it ends the player.</summary>
public sealed class LabProcess(Process process) : IDisposable
{
    public bool HasExited => process.HasExited;

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It left by itself.
        }

        process.Dispose();
    }
}

[CollectionDefinition(PlayerLab.Collection, DisableParallelization = true)]
public sealed class RealPlayersGroup;
