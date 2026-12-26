using ReelCabin.Core.Activity;
using ReelCabin.Core.Players.MediaControls;
using ReelCabin.Core.Settings;
using Microsoft.Win32;

namespace ReelCabin.Core.Players;

/// <summary>Finds installed media players and picks the one to play with.</summary>
public sealed class PlayerDetector
{
    public const string BuiltInId = "built-in";
    public const string CustomId = "custom";
    public const string MpvNetId = "mpv.net";
    public const string PotPlayerId = "potplayer";
    public const string KodiId = "kodi";

    private const string MpcHcId = "mpc-hc";

    // Resolve runs at every Play and every title page, so each warning is one entry that leaves when it stops being true.
    private const string NoPlayerKey = "player-none";
    private const string ChosenMissingKey = "player-chosen-missing";

    private sealed record Known(string Id, string Name, string DisplayNamePrefix, string[] ExeNames);

    private const string BuiltInName = "Built-in player";

    // Order matters: it is the "first detected" order. The built-in player comes before all of these.
    private static readonly Known[] Players =
    [
        new(MpcHcId, "MPC-HC", "MPC-HC", ["mpc-hc64.exe", "mpc-hc.exe"]),
        new("mpc-be", "MPC-BE", "MPC-BE", ["mpc-be64.exe", "mpc-be.exe"]),
        new("mpv", "mpv", "mpv", ["mpv.exe"]),
        new(MpvNetId, "mpv.net", "mpv.net", ["mpvnet.exe"]),
        new("vlc", "VLC", "VLC", ["vlc.exe"]),
        new(PotPlayerId, "PotPlayer", "PotPlayer", ["PotPlayerMini64.exe", "PotPlayerMini.exe"]),
        new(KodiId, "Kodi", "Kodi", ["kodi.exe"]),
    ];

    // Reading the registry takes tens of milliseconds and detection runs at every Play and title page, so the paths it names are
    // kept this long. Whether each file is still there is checked every time.
    private static readonly TimeSpan RegistryCacheLifetime = TimeSpan.FromMinutes(5);

    private readonly Func<string, bool> _fileExists;
    private readonly Func<IEnumerable<(string DisplayName, string? InstallLocation)>> _uninstallEntries;
    private readonly ActivityHub _hub;
    private readonly Func<StoreApp, bool> _storeAppInstalled;
    private readonly Func<string, IEnumerable<string>> _appPaths;
    private readonly TimeProvider _time;
    private readonly Func<bool> _builtIn;
    private RegistryPaths? _registry;

    private sealed record RegistryPaths(IReadOnlyList<(string Id, string Path)> Candidates, long ReadAt);

    /// <param name="uninstallEntries">Programs from the Uninstall keys, with the folder each is installed in.</param>
    /// <param name="storeAppInstalled">Whether a Microsoft Store player is installed (default: none is).</param>
    /// <param name="appPaths">The paths registered for a program file name under App Paths (default: none).</param>
    /// <param name="time">Times how long what the registry said is kept.</param>
    /// <param name="builtIn">Whether the app's own player can play here (default: it can't).</param>
    public PlayerDetector(
        Func<string, bool> fileExists,
        Func<IEnumerable<(string DisplayName, string? InstallLocation)>> uninstallEntries,
        ActivityHub hub,
        Func<StoreApp, bool>? storeAppInstalled = null,
        Func<string, IEnumerable<string>>? appPaths = null,
        TimeProvider? time = null,
        Func<bool>? builtIn = null)
    {
        _fileExists = fileExists;
        _uninstallEntries = uninstallEntries;
        _hub = hub;
        _storeAppInstalled = storeAppInstalled ?? (_ => false);
        _appPaths = appPaths ?? (_ => []);
        _time = time ?? TimeProvider.System;
        _builtIn = builtIn ?? (() => false);
    }

    /// <summary>A detector wired to the real file system, the registry's Uninstall and App Paths keys and the installed store apps.</summary>
    /// <param name="hub">Told when no player is found.</param>
    /// <param name="builtIn">Whether the app's own player can play here.</param>
    public static PlayerDetector CreateDefault(ActivityHub hub, Func<bool> builtIn) =>
        new(File.Exists, ReadUninstallEntries, hub, StoreAppHost.Instance.IsInstalled, ReadAppPaths, builtIn: builtIn);

    /// <summary>Makes the next detection read the registry again, for a player installed or removed since the last read.</summary>
    public void Refresh() => _registry = null;

    /// <summary>
    /// The players that can play here, one per player id. The app's own comes first. The others are looked for in the known
    /// install paths, then the registry's Uninstall and App Paths keys, then PATH, then Kodi in the Microsoft Store when
    /// no other Kodi is found. Media Player and Movies & TV come last, so a player the viewer installed is picked before them.
    /// </summary>
    public IReadOnlyList<PlayerInfo> Detect()
    {
        var found = new List<PlayerInfo>();

        void Add(string id, string exePath)
        {
            if (found.Any(p => p.Id == id)) return;
            var known = Players.First(p => p.Id == id);
            found.Add(new PlayerInfo(id, known.Name, exePath, TracksProgress: true));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        (string Id, string Path)[] knownPaths =
        [
            (MpcHcId, Path.Combine(programFiles, "MPC-HC", "mpc-hc64.exe")),
            (MpcHcId, Path.Combine(programFilesX86, "MPC-HC", "mpc-hc.exe")),
            ("mpc-be", Path.Combine(programFiles, "MPC-BE x64", "mpc-be64.exe")),
            ("mpv", Path.Combine(programFiles, "mpv", "mpv.exe")),
            (MpvNetId, Path.Combine(programFiles, "mpv.net", "mpvnet.exe")),
            (MpvNetId, Path.Combine(localPrograms, "mpv.net", "mpvnet.exe")),
            ("vlc", Path.Combine(programFiles, "VideoLAN", "VLC", "vlc.exe")),
            (PotPlayerId, Path.Combine(programFiles, "DAUM", "PotPlayer", "PotPlayerMini64.exe")),
            (PotPlayerId, Path.Combine(programFilesX86, "DAUM", "PotPlayer", "PotPlayerMini.exe")),
            (KodiId, Path.Combine(programFiles, "Kodi", "kodi.exe")),
        ];
        foreach (var (id, path) in knownPaths)
        {
            if (_fileExists(path)) Add(id, path);
        }

        foreach (var (id, path) in RegistryCandidates())
        {
            if (_fileExists(path)) Add(id, path);
        }

        var onPath = FindOnPath("mpv.exe");
        if (onPath is not null) Add("mpv", onPath);

        if (_storeAppInstalled(StoreApp.Kodi)) Add(KodiId, StoreApp.Kodi.ShellPath);

        var players = new List<PlayerInfo>();

        // It has no program of its own. The app's gives it an icon.
        if (_builtIn()) players.Add(new PlayerInfo(BuiltInId, BuiltInName, Environment.ProcessPath ?? "", TracksProgress: true));
        players.AddRange(found.OrderBy(p => Array.FindIndex(Players, k => k.Id == p.Id)));
        players.AddRange(StoreApp.All.Where(_storeAppInstalled).Select(app => new PlayerInfo(app.Id, app.Name, app.ShellPath, TracksProgress: true)));
        return players;
    }

    /// <summary>Every player a file can be opened in: the detected ones, then the custom program when its path is set and exists.</summary>
    public IReadOnlyList<PlayerInfo> Installed(AppSettings settings)
    {
        var players = Detect().ToList();
        if (Custom(settings) is { } custom) players.Add(custom);
        return players;
    }

    private PlayerInfo? Custom(AppSettings settings) =>
        settings.CustomPlayerPath is { } path && !string.IsNullOrWhiteSpace(path) && _fileExists(path)
            ? new PlayerInfo(CustomId, Path.GetFileNameWithoutExtension(path), path, TracksProgress: false)
            : null;

    /// <summary>
    /// The player to play with, or null when there is none. A missing player is one entry in the activity log however
    /// often this is asked, and the entry leaves once the player is found.
    /// </summary>
    public PlayerInfo? Resolve(AppSettings settings)
    {
        if (settings.DefaultPlayerId == CustomId)
        {
            if (Custom(settings) is { } custom)
            {
                _hub.Resolve(ChosenMissingKey);
                _hub.Resolve(NoPlayerKey);
                return custom;
            }

            _hub.Log(ActivityLevel.Warning, $"Player not found: {settings.CustomPlayerPath ?? "custom player"}", "Choose another player in Settings", ChosenMissingKey);
            return null;
        }

        var detected = Detect();

        var chosen = string.IsNullOrEmpty(settings.DefaultPlayerId) ? null : detected.FirstOrDefault(p => p.Id == settings.DefaultPlayerId);
        if (chosen is null && !string.IsNullOrEmpty(settings.DefaultPlayerId))
        {
            var name = (settings.DefaultPlayerId == BuiltInId ? BuiltInName : null)
                ?? Players.FirstOrDefault(p => p.Id == settings.DefaultPlayerId)?.Name
                ?? StoreApp.ById(settings.DefaultPlayerId)?.Name
                ?? settings.DefaultPlayerId;
            _hub.Log(ActivityLevel.Warning, $"Player not found: {name}", "Choose another player in Settings", ChosenMissingKey);
        }
        else
        {
            _hub.Resolve(ChosenMissingKey);
        }

        var player = chosen ?? detected.FirstOrDefault();
        if (player is null)
        {
            _hub.Log(ActivityLevel.Warning, "No media player found", "Install MPC-HC or choose a player in Settings", NoPlayerKey);
        }
        else
        {
            _hub.Resolve(NoPlayerKey);
        }

        return player;
    }

    private IReadOnlyList<(string Id, string Path)> RegistryCandidates()
    {
        var now = _time.GetTimestamp();
        if (_registry is { } cached && _time.GetElapsedTime(cached.ReadAt, now) < RegistryCacheLifetime) return cached.Candidates;

        var candidates = new List<(string, string)>();
        foreach (var (displayName, installLocation) in _uninstallEntries())
        {
            if (KnownByDisplayName(displayName) is not { } known || string.IsNullOrWhiteSpace(installLocation)) continue;

            var folder = installLocation.Trim().Trim('"');
            candidates.AddRange(known.ExeNames.Select(exe => (known.Id, Path.Combine(folder, exe))));
        }

        foreach (var known in Players)
        {
            foreach (var exe in known.ExeNames)
            {
                candidates.AddRange(_appPaths(exe).Select(path => (known.Id, path.Trim().Trim('"'))));
            }
        }

        _registry = new RegistryPaths(candidates, now);
        return candidates;
    }

    // The longest prefix wins: "mpv.net" also starts with "mpv".
    private static Known? KnownByDisplayName(string displayName) =>
        Players
            .Where(p => displayName.StartsWith(p.DisplayNamePrefix, StringComparison.OrdinalIgnoreCase))
            .MaxBy(p => p.DisplayNamePrefix.Length);

    /// <summary>
    /// The folder a program is installed in, from its Uninstall entry: InstallLocation, else the folder of the
    /// DisplayIcon file, else the folder of the uninstaller. Null when none of them names a file path, as with
    /// <c>MsiExec.exe /X{...}</c>.
    /// </summary>
    internal static string? InstallFolder(string? installLocation, string? displayIcon, string? uninstallString)
    {
        if (!string.IsNullOrWhiteSpace(installLocation)) return installLocation;
        return FolderOf(displayIcon) ?? FolderOf(uninstallString);
    }

    // "C:\x\vlc.exe",0 or C:\x\vlc.exe,0 or "C:\x\uninstall.exe" /S: the file is the quoted part, else up to ".exe".
    private static string? FolderOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        var text = command.Trim();
        string file;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end < 0) return null;
            file = text[1..end];
        }
        else
        {
            var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe < 0) return null;
            file = text[..(exe + ".exe".Length)];
        }

        return Path.IsPathFullyQualified(file) ? Path.GetDirectoryName(file) : null;
    }

    private string? FindOnPath(string exeName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exeName);
                if (_fileExists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry is skipped.
            }
        }

        return null;
    }

    private static readonly (RegistryHive Hive, RegistryView View)[] RegistryRoots =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32),
        (RegistryHive.CurrentUser, RegistryView.Registry64),
        (RegistryHive.CurrentUser, RegistryView.Registry32),
    ];

    private static IEnumerable<(string DisplayName, string? InstallLocation)> ReadUninstallEntries()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, view) in RegistryRoots)
        {
            foreach (var entry in ReadKey(hive, view, uninstall)) yield return entry;
        }
    }

    private static IEnumerable<string> ReadAppPaths(string exeName)
    {
        var subKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        var paths = new List<string>();
        foreach (var (hive, view) in RegistryRoots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(subKey);
                if (key?.GetValue(null) is string path && !string.IsNullOrWhiteSpace(path)) paths.Add(path);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // An unreadable key is skipped.
            }
        }

        return paths;
    }

    private static List<(string DisplayName, string? InstallLocation)> ReadKey(RegistryHive hive, RegistryView view, string subKey)
    {
        var entries = new List<(string, string?)>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(subKey);
            if (root is null) return entries;

            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var app = root.OpenSubKey(name);
                    // Only a player's entry has its folder read: there are hundreds of entries.
                    if (app?.GetValue("DisplayName") is string displayName && KnownByDisplayName(displayName) is not null)
                    {
                        entries.Add((displayName, InstallFolder(
                            app.GetValue("InstallLocation") as string,
                            app.GetValue("DisplayIcon") as string,
                            app.GetValue("UninstallString") as string)));
                    }
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // An unreadable entry is skipped.
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // An unreadable hive or view is skipped.
        }

        return entries;
    }
}
