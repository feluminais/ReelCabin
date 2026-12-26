using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MediaControls;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Players;

public class PlayerDetectorTests
{
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string ProgramFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    private static readonly string MpcHc = Path.Combine(ProgramFiles, "MPC-HC", "mpc-hc64.exe");
    private static readonly string Vlc = Path.Combine(ProgramFiles, "VideoLAN", "VLC", "vlc.exe");
    private static readonly string Mpv = Path.Combine(ProgramFiles, "mpv", "mpv.exe");

    private static PlayerDetector Create(
        ActivityHub hub,
        IEnumerable<string>? existing = null,
        IEnumerable<(string DisplayName, string? InstallLocation)>? entries = null,
        Func<bool>? builtIn = null)
    {
        var files = new HashSet<string>(existing ?? [], StringComparer.OrdinalIgnoreCase);
        var uninstall = (entries ?? []).ToArray();
        return new PlayerDetector(files.Contains, () => uninstall, hub, builtIn: builtIn);
    }

    [Fact]
    public void FindsMpcHcAtProgramFiles()
    {
        var detector = Create(new ActivityHub(), existing: [MpcHc]);

        var player = Assert.Single(detector.Detect());

        Assert.Equal("mpc-hc", player.Id);
        Assert.Equal("MPC-HC", player.Name);
        Assert.Equal(MpcHc, player.ExePath);
        Assert.True(player.TracksProgress);
    }

    [Fact]
    public void FindsFromUninstallRegistry()
    {
        var installDir = Path.Combine("D:\\", "Apps", "VLC");
        var detector = Create(
            new ActivityHub(),
            existing: [Path.Combine(installDir, "vlc.exe")],
            entries:
            [
                ("Some Other Tool", Path.Combine("D:\\", "Apps", "Other")),
                ("VLC media player", installDir),
                ("mpv", null),
            ]);

        var player = Assert.Single(detector.Detect());

        Assert.Equal("vlc", player.Id);
        Assert.Equal(Path.Combine(installDir, "vlc.exe"), player.ExePath);
    }

    [Fact]
    public void FindsMpvNetFromUninstallRegistry_AsItself_NotAsMpv()
    {
        var installDir = Path.Combine("D:\\", "Apps", "mpv.net");
        var detector = Create(
            new ActivityHub(),
            existing: [Path.Combine(installDir, "mpvnet.exe")],
            entries: [("mpv.net", installDir)]);

        var player = Assert.Single(detector.Detect());

        Assert.Equal("mpv.net", player.Id);
        Assert.Equal("mpv.net", player.Name);
        Assert.Equal(Path.Combine(installDir, "mpvnet.exe"), player.ExePath);
    }

    [Fact]
    public void FindsPotPlayer_The32BitExeWhenThatIsTheOneInstalled()
    {
        var at64 = Path.Combine(ProgramFiles, "DAUM", "PotPlayer", "PotPlayerMini64.exe");
        var installDir = Path.Combine("D:\\", "Apps", "PotPlayer");
        var at32 = Path.Combine(installDir, "PotPlayerMini.exe");

        var found64 = Assert.Single(Create(new ActivityHub(), existing: [at64]).Detect());
        var found32 = Assert.Single(Create(new ActivityHub(), existing: [at32], entries: [("PotPlayer-64 bit", installDir)]).Detect());

        Assert.Equal(("potplayer", "PotPlayer", at64, true), (found64.Id, found64.Name, found64.ExePath, found64.TracksProgress));
        Assert.Equal(("potplayer", at32), (found32.Id, found32.ExePath));
    }

    [Theory]
    [InlineData(@"D:\Apps\VLC\", @"D:\x\vlc.exe,0", null, @"D:\Apps\VLC\")]
    [InlineData(null, @"""D:\Apps\VLC\vlc.exe"",0", null, @"D:\Apps\VLC")]
    [InlineData("", @"D:\Apps\VLC\vlc.exe,0", null, @"D:\Apps\VLC")]
    [InlineData(null, null, @"""D:\Apps\PotPlayer\uninstall.exe"" /S", @"D:\Apps\PotPlayer")]
    [InlineData(null, "", @"D:\Program Files\Kodi\Uninstall.exe", @"D:\Program Files\Kodi")]
    [InlineData(null, "vlc.exe", "MsiExec.exe /X{CE89C965-83BD-413A-9EF6-7F5F0B3E741E}", null)]
    [InlineData(null, @"""D:\Apps\VLC\vlc.exe", null, null)]
    public void InstallFolder_FallsBackToTheIconThenTheUninstaller(string? installLocation, string? displayIcon, string? uninstallString, string? expected) =>
        Assert.Equal(expected, PlayerDetector.InstallFolder(installLocation, displayIcon, uninstallString));

    [Fact]
    public void FindsFromAppPaths()
    {
        var vlc = Path.Combine("D:\\", "Apps", "VLC", "vlc.exe");
        var detector = new PlayerDetector(
            path => path == vlc,
            () => [],
            new ActivityHub(),
            appPaths: exe => exe == "vlc.exe" ? [Path.Combine("D:\\", "Gone", "vlc.exe"), $"\"{vlc}\""] : []);

        var player = Assert.Single(detector.Detect());

        Assert.Equal(("vlc", vlc), (player.Id, player.ExePath));
    }

    [Fact]
    public void RegistryIsReadOncePerFiveMinutes_OrAfterRefresh()
    {
        var clock = new ManualClock();
        var reads = 0;
        var detector = new PlayerDetector(_ => false, () => { reads++; return []; }, new ActivityHub(), time: clock);

        detector.Detect();
        detector.Resolve(new AppSettings());
        clock.Advance(TimeSpan.FromMinutes(4));
        detector.Detect();
        Assert.Equal(1, reads);

        clock.Advance(TimeSpan.FromMinutes(1));
        detector.Detect();
        Assert.Equal(2, reads);

        detector.Refresh();
        detector.Detect();
        Assert.Equal(3, reads);
    }

    [Fact]
    public void RemovedPlayer_IsGoneAtOnce_ThoughTheRegistryStillNamesIt()
    {
        var installDir = Path.Combine("D:\\", "Apps", "VLC");
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(installDir, "vlc.exe") };
        var detector = new PlayerDetector(installed.Contains, () => [("VLC media player", installDir)], new ActivityHub());

        Assert.Single(detector.Detect());
        installed.Clear();

        Assert.Empty(detector.Detect());
    }

    [Fact]
    public void FindsKodiAtProgramFiles()
    {
        var kodi = Path.Combine(ProgramFiles, "Kodi", "kodi.exe");

        var player = Assert.Single(Create(new ActivityHub(), existing: [kodi]).Detect());

        Assert.Equal(("kodi", "Kodi", kodi, true), (player.Id, player.Name, player.ExePath, player.TracksProgress));
    }

    [Fact]
    public void StoreApps_AreListedWhenInstalled_AfterThePlayersWithAnExe()
    {
        var detector = new PlayerDetector(path => path == Vlc, () => [], new ActivityHub(), app => app == StoreApp.MoviesAndTv);

        var players = detector.Detect();

        Assert.Equal(["vlc", "movies-tv"], players.Select(p => p.Id));
        Assert.Equal(
            ("Movies & TV", @"shell:AppsFolder\Microsoft.ZuneVideo_8wekyb3d8bbwe!Microsoft.ZuneVideo", true),
            (players[1].Name, players[1].ExePath, players[1].TracksProgress));
        Assert.Equal("movies-tv", detector.Resolve(new AppSettings { DefaultPlayerId = "movies-tv" })?.Id);
    }

    [Fact]
    public void StoreKodi_IsListedInKodisPlace_WhenNoOtherKodiIsFound()
    {
        var detector = new PlayerDetector(path => path == Vlc, () => [], new ActivityHub(), app => app == StoreApp.Kodi || app == StoreApp.MoviesAndTv);

        var players = detector.Detect();

        Assert.Equal(["vlc", "kodi", "movies-tv"], players.Select(p => p.Id));
        Assert.Equal(("Kodi", @"shell:AppsFolder\XBMCFoundation.Kodi_4n2hpmxwrvr6p!Kodi", true), (players[1].Name, players[1].ExePath, players[1].TracksProgress));
    }

    [Fact]
    public void KodiFromKodiTv_WinsOverStoreKodi()
    {
        var kodi = Path.Combine(ProgramFiles, "Kodi", "kodi.exe");
        var detector = new PlayerDetector(path => path == kodi, () => [], new ActivityHub(), app => app == StoreApp.Kodi);

        var player = Assert.Single(detector.Detect());

        Assert.Equal(kodi, player.ExePath);
    }

    [Fact]
    public void Resolve_StoreAppNoLongerInstalled_IsNamedInTheMessage()
    {
        var hub = new ActivityHub();
        var detector = Create(hub, existing: [MpcHc]);

        var player = detector.Resolve(new AppSettings { DefaultPlayerId = "media-player" });

        Assert.Equal("mpc-hc", player?.Id);
        Assert.Equal("Player not found: Media Player", Assert.Single(hub.Recent).Message);
    }

    [Fact]
    public void KnownPathWinsOverRegistryEntryForSamePlayer()
    {
        var registryDir = Path.Combine("D:\\", "Apps", "VLC");
        var detector = Create(
            new ActivityHub(),
            existing: [Vlc, Path.Combine(registryDir, "vlc.exe")],
            entries: [("VLC media player", registryDir)]);

        var player = Assert.Single(detector.Detect());

        Assert.Equal(Vlc, player.ExePath);
    }

    [Fact]
    public void DefaultsToMpcHc()
    {
        var detector = Create(new ActivityHub(), existing: [Vlc, MpcHc]);

        var player = detector.Resolve(new AppSettings());

        Assert.NotNull(player);
        Assert.Equal("mpc-hc", player.Id);
    }

    [Fact]
    public void BuiltInPlayer_ComesFirst_AndPlaysWhenNothingWasChosen()
    {
        var detector = Create(new ActivityHub(), existing: [Vlc, MpcHc], builtIn: () => true);

        Assert.Equal(["built-in", "mpc-hc", "vlc"], detector.Detect().Select(p => p.Id));
        Assert.Equal("Built-in player", detector.Resolve(new AppSettings())?.Name);
        Assert.Equal("vlc", detector.Resolve(new AppSettings { DefaultPlayerId = "vlc" })?.Id);
    }

    [Fact]
    public void BuiltInPlayer_ThatCannotPlayHere_IsNotListed_AndIsNamedWhenItWasChosen()
    {
        var hub = new ActivityHub();
        var detector = Create(hub, existing: [MpcHc], builtIn: () => false);

        Assert.Equal("mpc-hc", detector.Resolve(new AppSettings { DefaultPlayerId = "built-in" })?.Id);
        Assert.Equal("Player not found: Built-in player", Assert.Single(hub.Recent).Message);
    }

    [Fact]
    public void Resolve_UsesNamedDefault_WhenDetected()
    {
        var detector = Create(new ActivityHub(), existing: [Vlc, MpcHc]);

        var player = detector.Resolve(new AppSettings { DefaultPlayerId = "vlc" });

        Assert.Equal("vlc", player?.Id);
    }

    [Fact]
    public void Resolve_NamedDefaultNotInstalled_LogsAndFallsBackToMpcHc()
    {
        var hub = new ActivityHub();
        var detector = Create(hub, existing: [MpcHc]);

        var player = detector.Resolve(new AppSettings { DefaultPlayerId = "mpv" });

        Assert.Equal("mpc-hc", player?.Id);
        var entry = Assert.Single(hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.Equal("Player not found: mpv", entry.Message);
    }

    [Fact]
    public void Resolve_NoMpcHc_FallsBackToFirstDetected()
    {
        var detector = Create(new ActivityHub(), existing: [Mpv, Vlc]);

        var player = detector.Resolve(new AppSettings());

        Assert.Equal("mpv", player?.Id);
    }

    [Fact]
    public void Resolve_CustomPath_ExistingExe_ReturnsCustomPlayer()
    {
        var custom = Path.Combine("D:\\", "Tools", "potplayer.exe");
        var detector = Create(new ActivityHub(), existing: [custom, MpcHc]);

        var player = detector.Resolve(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = custom });

        Assert.NotNull(player);
        Assert.Equal("custom", player.Id);
        Assert.Equal(custom, player.ExePath);
        Assert.False(player.TracksProgress);
    }

    [Fact]
    public void CustomPath_MissingExe_ResolvesNull_AndMessage()
    {
        var hub = new ActivityHub();
        var detector = Create(hub, existing: [MpcHc]);
        var missing = Path.Combine("D:\\", "Tools", "gone.exe");

        var player = detector.Resolve(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = missing });

        Assert.Null(player);
        var entry = Assert.Single(hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.Equal($"Player not found: {missing}", entry.Message);
        Assert.False(string.IsNullOrWhiteSpace(entry.Hint));
    }

    [Fact]
    public void NoPlayers_ReturnsEmpty()
    {
        var hub = new ActivityHub();
        var detector = Create(hub);

        Assert.Empty(detector.Detect());
        Assert.Null(detector.Resolve(new AppSettings()));

        var entry = Assert.Single(hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.Equal("No media player found", entry.Message);
        Assert.Equal("Install MPC-HC or choose a player in Settings", entry.Hint);
    }

    // Every Play and every title page asks, so the warning must not pile up.
    [Fact]
    public void NoPlayers_AskedAgain_IsStillOneEntry_ThatLeavesWhenAPlayerIsFound()
    {
        var hub = new ActivityHub();
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var detector = new PlayerDetector(installed.Contains, () => [], hub);

        detector.Resolve(new AppSettings());
        detector.Resolve(new AppSettings());

        Assert.Equal("No media player found", Assert.Single(hub.Recent).Message);

        installed.Add(MpcHc);
        Assert.NotNull(detector.Resolve(new AppSettings()));

        Assert.Empty(hub.Recent);
    }

    [Fact]
    public void ChosenPlayerMissing_AskedAgain_IsStillOneEntry_ThatLeavesWhenItIsBack()
    {
        var hub = new ActivityHub();
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MpcHc };
        var detector = new PlayerDetector(installed.Contains, () => [], hub);
        var settings = new AppSettings { DefaultPlayerId = "vlc" };

        detector.Resolve(settings);
        detector.Resolve(settings);

        Assert.Equal("Player not found: VLC", Assert.Single(hub.Recent).Message);

        installed.Add(Vlc);
        Assert.Equal("vlc", detector.Resolve(settings)?.Id);

        Assert.Empty(hub.Recent);
    }
}
