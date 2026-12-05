using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-settings-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly List<string> _opened = [];
    private readonly HashSet<string> _existingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string DisplayName, string? InstallLocation)> _installed = [];
    private string? _browsed;

    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    private PlayerDetector Detector => new(path => _existingFiles.Contains(path), () => _installed, _hub);

    private SettingsViewModel Create(SettingsStore? store = null) => new(
        store ?? Store, Detector, _hub,
        browsePlayer: () => Task.FromResult(_browsed),
        openUrl: _opened.Add);

    private static async Task LoadAsync(SettingsViewModel vm)
    {
        await vm.LoadPlayersAsync();
        Ui.Flush();
    }

    [AvaloniaFact]
    public void VoteCountsSwitchPersists_AndUpdatesTheRatingDisplayPreference()
    {
        var store = Store;
        var ratings = new RatingSwitches(store);
        var model = Create(store);
        var view = new SettingsView { DataContext = model };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            var toggle = view.FindControl<ToggleSwitch>("VoteCountsSwitch")!;
            Assert.False(toggle.IsChecked);
            toggle.SetCurrentValue(ToggleSwitch.IsCheckedProperty, true);
            Assert.True(ratings.Current.ShowVoteCounts);
            Assert.True(Store.Load().Ratings.ShowVoteCounts);
        }
        finally
        {
            window.Close();
        }
    }

    // A fake provider that is "no key" until the settings file holds one, and counts what it was asked.
    private sealed class KeyGatedProvider(Func<AppSettings> settings) : IMetadataProvider
    {
        public int Searches;

        public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(settings().TmdbKey)) throw new MetadataUnavailableException(UnavailableReason.NoKey);
            Interlocked.Increment(ref Searches);
            return Task.FromResult<IReadOnlyList<SearchCandidate>>([]);
        }

        public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) => throw new NotSupportedException();

        public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
            Task.FromResult<(int TmdbId, TitleKind Kind)?>(null);

        public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => throw new NotSupportedException();

        public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public void PlaybackDefaults_LoadAndSaveSeparately()
    {
        var model = Create();
        Assert.Null(model.TrackPreferences.Audio?.Code);
        Assert.Null(model.TrackPreferences.Subtitles?.Code);

        model.TrackPreferences.Audio = model.TrackPreferences.AudioOptions.Single(o => o.Code == "uk");
        model.TrackPreferences.Subtitles = model.TrackPreferences.SubtitleOptions.Single(o => o.Code == PlaybackTracks.Off);

        var reopened = Create();
        Assert.Equal(new PlaybackTracks("uk", PlaybackTracks.Off), reopened.TrackPreferences.Choice);
    }

    [AvaloniaFact]
    public void PlaybackDefaults_AreEditableInTheSettingsView()
    {
        var view = new SettingsView { DataContext = Create() };
        var window = new Window { Width = 680, Height = 720, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var tracks = view.GetVisualDescendants().OfType<TrackPreferencesView>().Single();
            tracks.BringIntoView();
            Ui.Flush();
            var pickers = tracks.GetVisualDescendants().OfType<ComboBox>().ToArray();
            Assert.Equal(2, pickers.Length);
            pickers[0].SelectedItem = pickers[0].Items.Cast<TrackOption>().Single(o => o.Code == "ja");
            pickers[1].SelectedItem = pickers[1].Items.Cast<TrackOption>().Single(o => o.Code == "en");
            Ui.Flush();

            Assert.Equal(new PlaybackTracks("ja", "en"), Store.Load().PlaybackTracks);
            Capture(window, "playback-defaults");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TrackDialog_UsesTheSelectedPlayerAndReturnsTheOnePlayChoices()
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var player = new PlayerInfo("mpc-hc", "MPC-HC", @"C:\Tools\mpc-hc64.exe", TracksProgress: true);
            var defaults = new PlaybackTracks("ja", PlaybackTracks.Off);
            var dialog = new TrackPreferencesDialog([player], player.Id, defaults);
            var answer = dialog.ShowDialog<TrackStart?>(owner);
            Ui.Flush();
            Capture(dialog, "playback-this-video");
            var subtitles = dialog.GetVisualDescendants().OfType<TrackPreferencesView>().Single();
            var tracks = Assert.IsType<TrackPreferencesViewModel>(subtitles.DataContext);
            tracks.Subtitles = tracks.SubtitleOptions.Single(o => o.Code == "en");
            dialog.FindControl<Button>("PlayButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(new TrackStart(player.Id, new PlaybackTracks("ja", "en")), await answer);
        }
        finally
        {
            owner.Close();
        }
    }

    private static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("REELCABIN_TRACK_PREVIEW") is not { } folder) return;
        window.UpdateLayout();
        using var shot = window.CaptureRenderedFrame();
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        shot!.Save(output, PngBitmapEncoderOptions.Default);
    }

    [Fact]
    public void RatingSource_ShowsTheSavedChoice_WithoutSavingIt()
    {
        var store = Store;
        store.Save(new AppSettings { RatingSource = RatingSource.Imdb, OmdbKey = "abc" });
        var changes = 0;
        store.Changed += _ => changes++;

        var vm = Create(store);

        Assert.True(vm.ImdbRatings);
        Assert.Equal("abc", vm.OmdbKey);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void TurningOnImdbRatings_SavesWhichRatingIsShownFirst()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ShowOmdbKey); // the OMDb key is there with or without the choice

        vm.ImdbRatings = true;

        Assert.Equal(RatingSource.Imdb, store.Load().RatingSource);

        vm.ImdbRatings = false;

        Assert.Equal(RatingSource.Tmdb, store.Load().RatingSource);
    }

    [Fact]
    public void TheRatingChoice_ShowsOnlyOnceBothKeysAreSaved()
    {
        var vm = Create();
        Assert.False(vm.ShowRatingSource);

        vm.TmdbKey = "tmdb";
        vm.SaveKeyCommand.Execute(null);
        Assert.False(vm.ShowRatingSource);

        vm.OmdbKey = "omdb";
        Assert.False(vm.ShowRatingSource); // typed, not saved
        vm.SaveOmdbKeyCommand.Execute(null);
        Assert.True(vm.ShowRatingSource);

        vm.TmdbKey = "";
        vm.SaveKeyCommand.Execute(null);
        Assert.False(vm.ShowRatingSource);
    }

    [Fact]
    public void ScrollLongText_LoadsAndSaves()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ScrollLongText);

        vm.ScrollLongText = false;

        Assert.False(store.Load().ScrollLongText);
        Assert.False(Create(store).ScrollLongText);
    }

    [Fact]
    public void LowSpecMode_IsOffByDefault_AndItsPartsLoadAndSave()
    {
        var store = Store;
        var vm = Create(store);
        Assert.False(vm.LowSpecOn);
        Assert.True(vm.StillMotion);
        Assert.True(vm.DisableSmoothScrolling);
        Assert.True(vm.LightPosters);
        Assert.True(vm.CanScrollLongText);

        vm.LowSpecOn = true;
        Assert.False(vm.CanScrollLongText);
        vm.DisableSmoothScrolling = false;
        vm.LightPosters = false;

        Assert.Equal(new LowSpecSettings { On = true, DisableSmoothScrolling = false, LightPosters = false }, store.Load().LowSpec);
        var again = Create(store);
        Assert.True(again.LowSpecOn);
        Assert.True(again.StillMotion);
        Assert.False(again.DisableSmoothScrolling);
        Assert.False(again.LightPosters);

        again.StillMotion = false;
        Assert.True(again.CanScrollLongText);
    }

    [Fact]
    public void TheRatingSwitches_ShowWhatIsSaved()
    {
        var store = Store;
        store.Save(new AppSettings
        {
            Ratings = new RatingVisibility { Imdb = false, ContinueWatching = false, Movies = false },
        });

        var vm = Create(store);

        Assert.Equal(
            (true, false, false, true, false, true),
            (vm.TmdbRatingsOn, vm.ImdbRatingsOn, vm.ContinueWatchingRatings, vm.RecentlyAddedRatings, vm.MovieRatings, vm.ShowsRatings));
    }

    [Fact]
    public void EachRatingSwitch_SavesItsOwnChoice()
    {
        var store = Store;
        var vm = Create(store);

        vm.TmdbRatingsOn = false;
        Assert.Equal(new RatingVisibility { Tmdb = false }, store.Load().Ratings);
        vm.TmdbRatingsOn = true;

        vm.ImdbRatingsOn = false;
        Assert.Equal(new RatingVisibility { Imdb = false }, store.Load().Ratings);
        vm.ImdbRatingsOn = true;

        vm.ContinueWatchingRatings = false;
        Assert.Equal(new RatingVisibility { ContinueWatching = false }, store.Load().Ratings);
        vm.ContinueWatchingRatings = true;

        vm.RecentlyAddedRatings = false;
        Assert.Equal(new RatingVisibility { RecentlyAdded = false }, store.Load().Ratings);
        vm.RecentlyAddedRatings = true;

        vm.MovieRatings = false;
        Assert.Equal(new RatingVisibility { Movies = false }, store.Load().Ratings);
        vm.MovieRatings = true;

        vm.ShowsRatings = false;
        Assert.Equal(new RatingVisibility { Shows = false }, store.Load().Ratings);
    }

    [Fact]
    public void TheIconSwitches_LoadAndSaveTheirOwnChoice()
    {
        var store = Store;
        store.Save(new AppSettings { Ratings = new RatingVisibility { TmdbIcon = false } });
        var vm = Create(store);
        Assert.Equal((false, true), (vm.TmdbIconOn, vm.ImdbIconOn));

        vm.TmdbIconOn = true;
        vm.ImdbIconOn = false;

        Assert.Equal(new RatingVisibility { ImdbIcon = false }, store.Load().Ratings);
    }

    [Theory]
    [InlineData("t", null, true, false)]
    [InlineData(null, "o", false, true)]
    [InlineData("t", "o", true, true)]
    [InlineData(null, null, true, true)]
    public void AnIconSwitch_ShowsForEachSourceTheKeysBring(string? tmdb, string? omdb, bool tmdbSwitch, bool imdbSwitch)
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = tmdb, OmdbKey = omdb });

        var vm = Create(store);

        Assert.Equal((tmdbSwitch, imdbSwitch), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
    }

    [Fact]
    public void AnIconSwitch_GoesWithItsSourcesRatings()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var vm = Create(store);
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        vm.TmdbRatingsOn = false;
        Assert.Equal((false, true), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
        vm.ImdbRatingsOn = false;
        Assert.Equal((false, false), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
        Assert.Contains(nameof(vm.ShowTmdbIconSwitch), told);
        Assert.Contains(nameof(vm.ShowImdbIconSwitch), told);

        vm.OmdbKey = "";
        vm.SaveOmdbKeyCommand.Execute(null);
        Assert.Equal((true, false), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
    }

    [Fact]
    public void TheRatingOrder_IsAChoiceOnlyWhileBothSourcesAreOn()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var vm = Create(store);
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.True(vm.ShowRatingOrder);

        vm.ImdbRatingsOn = false;
        Assert.False(vm.ShowRatingOrder);
        Assert.Contains(nameof(vm.ShowRatingOrder), told);

        vm.ImdbRatingsOn = true;
        Assert.True(vm.ShowRatingOrder);

        vm.OmdbKey = "";
        vm.SaveOmdbKeyCommand.Execute(null);
        Assert.False(vm.ShowRatingOrder);
    }

    [Fact]
    public void SaveOmdbKey_TrimsStoresAndReportsTheResult()
    {
        var store = Store;
        var vm = Create(store);

        vm.OmdbKey = "  abc123  ";
        vm.SaveOmdbKeyCommand.Execute(null);

        Assert.Equal("abc123", store.Load().OmdbKey);
        Assert.Equal("abc123", vm.OmdbKey);
        Assert.Equal("Saved", vm.OmdbKeyStatus);

        vm.OmdbKey = "";
        vm.SaveOmdbKeyCommand.Execute(null);

        Assert.Null(store.Load().OmdbKey);
        Assert.Equal("Key removed", vm.OmdbKeyStatus);
    }

    [Fact]
    public void EditingTheOmdbKey_ClearsItsStatus()
    {
        var vm = Create();
        vm.OmdbKey = "abc";
        vm.SaveOmdbKeyCommand.Execute(null);

        vm.OmdbKey = "abcd";

        Assert.Equal("", vm.OmdbKeyStatus);
    }

    [Fact]
    public void TheOmdbHelpLink_OpensOmdbsKeyPage()
    {
        var vm = Create();

        vm.OpenOmdbHelpCommand.Execute(null);

        Assert.Equal(["https://www.omdbapi.com/apikey.aspx"], _opened);
    }

    [Fact]
    public void TheIMDbCredit_IsShownWhileAnOmdbKeyIsSaved()
    {
        var vm = Create();
        Assert.False(vm.ShowImdbCredit);

        vm.OmdbKey = "omdb";
        vm.SaveOmdbKeyCommand.Execute(null);

        Assert.True(vm.ShowImdbCredit);
        Assert.Equal("Ratings from IMDb via OMDb.", vm.ImdbCredit);
    }

    [Fact]
    public void FollowOtherPlayers_ShowsTheSavedChoices_WithoutSavingThem()
    {
        var store = Store;
        store.Save(new AppSettings { FollowOtherPlayers = false, VlcWebPort = 9090, VlcWebPassword = "secret" });
        var changes = 0;
        store.Changed += _ => changes++;

        var vm = Create(store);

        Assert.False(vm.FollowOtherPlayers);
        Assert.Equal("9090", vm.VlcPort);
        Assert.Equal("secret", vm.VlcPassword);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Display_ShowsTheSavedSizes_WithoutSavingThem()
    {
        var store = Store;
        store.Save(new AppSettings { UiSizePercent = 130, PosterSize = PosterSize.Large, GrowWithWindow = false });
        var changes = 0;
        store.Changed += _ => changes++;

        var vm = Create(store);

        Assert.Equal(130, vm.SelectedUiSize?.Percent);
        Assert.Equal(PosterSize.Large, vm.SelectedPosterSize?.Size);
        Assert.False(vm.GrowWithWindow);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void ThemeChoiceSurvivesReload_AndUnknownIdsUseDefault()
    {
        var store = Store;
        store.Save(new AppSettings { ThemeId = "unknown", UiSizePercent = 115 });
        var vm = Create(store);
        Assert.Equal("default", vm.SelectedTheme?.Id);
        foreach (var option in vm.ThemeOptions.Skip(1))
        {
            vm.SelectedTheme = option;
            Assert.Equal(option.Id, Create(store).SelectedTheme?.Id);
        }
        Assert.Equal(115, store.Load().UiSizePercent);
    }

    [Theory]
    [InlineData(Avalonia.Platform.PlatformThemeVariant.Light, "Default (Light)")]
    [InlineData(Avalonia.Platform.PlatformThemeVariant.Dark, "Default (Dark)")]
    [InlineData(null, "Default")]
    public void DefaultTheme_NamesTheModeWindowsIsIn(Avalonia.Platform.PlatformThemeVariant? windows, string label) =>
        Assert.Equal(label, ThemeOption.DefaultLabel(windows));

    [Fact]
    public void EachDisplayChoiceAndToggle_IsSaved()
    {
        var vm = Create();

        vm.SelectedUiSize = vm.UiSizeOptions.Single(o => o.Percent == 115);
        vm.SelectedPosterSize = vm.PosterSizeOptions.Single(o => o.Size == PosterSize.Small);
        vm.GrowWithWindow = false;
        vm.FollowOtherPlayers = false;

        var saved = Store.Load();
        Assert.Equal(115, saved.UiSizePercent);
        Assert.Equal(PosterSize.Small, saved.PosterSize);
        Assert.False(saved.GrowWithWindow);
        Assert.False(saved.FollowOtherPlayers);
    }

    [Fact]
    public void AntiSpoiler_CastEpisodeCount_DefaultsOff_LoadsAndSaves()
    {
        var store = Store;
        var vm = Create(store);
        Assert.False(vm.ShowCastEpisodeCount);

        vm.ShowCastEpisodeCount = true;
        Assert.True(store.Load().ShowCastEpisodeCount);

        var changes = 0;
        store.Changed += _ => changes++;
        var reloaded = Create(store);
        Assert.True(reloaded.ShowCastEpisodeCount);
        Assert.Equal(0, changes);
    }

    [AvaloniaFact]
    public void Display_SeriesEpisodeCounts_DefaultsOff_LoadsAndSaves()
    {
        var store = Store;
        var vm = Create(store);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Content = view };
        window.Show();
        try
        {
            var counts = view.FindControl<ToggleSwitch>("SeriesEpisodeCountsSwitch")!;
            Assert.False(counts.IsChecked);
            counts.SetCurrentValue(ToggleSwitch.IsCheckedProperty, true);
            Assert.True(Create(store).ShowSeriesEpisodeCounts);
            counts.SetCurrentValue(ToggleSwitch.IsCheckedProperty, false);
            Assert.False(store.Load().ShowSeriesEpisodeCounts);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void SaveVlc_StoresThePortAndPassword()
    {
        var vm = Create();
        vm.VlcPort = " 9090 ";
        vm.VlcPassword = " secret ";

        vm.SaveVlcCommand.Execute(null);

        var saved = Store.Load();
        Assert.Equal(9090, saved.VlcWebPort);
        Assert.Equal("secret", saved.VlcWebPassword);
        Assert.Equal("Saved", vm.FollowStatus);
        Assert.Equal("9090", vm.VlcPort);
    }

    [Fact]
    public void SaveMpc_StoresThePort_AndLeavesVlcAlone()
    {
        var store = Store;
        store.Save(new AppSettings { VlcWebPort = 9090, VlcWebPassword = "secret" });
        var vm = Create(store);
        Assert.Equal("13579", vm.MpcPort);
        vm.MpcPort = " 13580 ";

        vm.SaveMpcCommand.Execute(null);

        var saved = Store.Load();
        Assert.Equal(13580, saved.MpcWebPort);
        Assert.Equal(9090, saved.VlcWebPort);
        Assert.Equal("secret", saved.VlcWebPassword);
        Assert.Equal("Saved", vm.FollowStatus);
    }

    [Fact]
    public void SaveVlc_EmptyPassword_ClearsIt()
    {
        var store = Store;
        store.Save(new AppSettings { VlcWebPassword = "secret" });
        var vm = Create(store);
        vm.VlcPassword = "";

        vm.SaveVlcCommand.Execute(null);

        Assert.Null(Store.Load().VlcWebPassword);
    }

    [Theory]
    [InlineData(false, "abc")]
    [InlineData(false, "0")]
    [InlineData(false, "70000")]
    [InlineData(true, "abc")]
    [InlineData(true, "0")]
    [InlineData(true, "70000")]
    [InlineData(true, "-5")]
    public void SaveFollowPort_BadPort_SavesNothingAndSaysSo(bool vlc, string port)
    {
        var vm = Create();
        if (vlc)
        {
            vm.VlcPort = port;
            vm.VlcPassword = "secret";
            vm.SaveVlcCommand.Execute(null);
        }
        else
        {
            vm.MpcPort = port;
            vm.SaveMpcCommand.Execute(null);
        }

        var saved = Store.Load();
        Assert.Equal(13579, saved.MpcWebPort);
        Assert.Equal(8080, saved.VlcWebPort);
        Assert.Null(saved.VlcWebPassword);
        Assert.Equal("The port is a number from 1 to 65535.", vm.FollowStatus);
    }

    [Fact]
    public void FollowStatus_ClearsWhileTheUserEdits()
    {
        var vm = Create();
        vm.SaveVlcCommand.Execute(null);
        Assert.Equal("Saved", vm.FollowStatus);

        vm.VlcPassword = "x";

        Assert.Equal("", vm.FollowStatus);
    }

    [AvaloniaFact]
    public async Task TmdbKey_SaveTriggersIdentification()
    {
        KeyGatedProvider? provider = null;
        using var stack = new ShellStack(services => services.AddSingleton<IMetadataProvider>(sp =>
            provider = new KeyGatedProvider(sp.GetRequiredService<SettingsStore>().Load)));
        var root = stack.MakeLibrary("Movies", "Heat (1995).mkv");
        await stack.Actions.AddAsync(root); // scans and tries to identify: no key, so it waits
        await stack.Actions.WhenIdleAsync();
        var identification = stack.Services.GetRequiredService<ReelCabin.Core.Identification.IdentificationService>();
        identification.Start(); // listens for a new key, as AppHost does
        await identification.WhenIdleAsync();
        Assert.NotNull(provider);
        Assert.Equal(0, provider.Searches);

        var vm = new SettingsViewModel(stack.Settings, Detector, stack.Hub, () => Task.FromResult<string?>(null), _ => { });
        vm.TmdbKey = "  abc123  ";
        vm.SaveKeyCommand.Execute(null);
        await identification.WhenIdleAsync();

        Assert.Equal("abc123", stack.Settings.Load().TmdbKey);
        Assert.True(provider.Searches > 0, "saving the key should have restarted identification");
    }

    [AvaloniaFact]
    public void TmdbKey_Save_KeepsOtherSettings_AndEmptyRemovesTheKey()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "old", DefaultPlayerId = "vlc", FfprobePath = @"C:\tools\ffprobe.exe" });
        var vm = Create(store);
        Assert.Equal("old", vm.TmdbKey);

        vm.TmdbKey = "new";
        vm.SaveKeyCommand.Execute(null);
        var saved = store.Load();
        Assert.Equal("new", saved.TmdbKey);
        Assert.Equal("vlc", saved.DefaultPlayerId);
        Assert.Equal(@"C:\tools\ffprobe.exe", saved.FfprobePath);
        Assert.Equal("Saved", vm.KeyStatus);

        vm.TmdbKey = "   ";
        vm.SaveKeyCommand.Execute(null);
        Assert.Null(store.Load().TmdbKey);
        Assert.Equal("Key removed", vm.KeyStatus);
    }

    [AvaloniaFact]
    public void Saving_WhenTheSettingsFileCannotBeRead_SavesNothing_AndSaysSo()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "old", DefaultPlayerId = "vlc" });
        var vm = Create(store);

        using (new FileStream(Path.Combine(_dir, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            vm.TmdbKey = "new";
            vm.SaveKeyCommand.Execute(null);
        }

        Assert.Equal("Settings weren't saved because they couldn't be read. Restart ReelCabin and try again.", vm.KeyStatus);
        var entry = _hub.Recent[^1];
        Assert.Equal(ActivityLevel.Error, entry.Level);
        Assert.StartsWith("Couldn't read settings: ", entry.Message);
        Assert.Equal("Close any program that has settings.json open, then restart ReelCabin.", entry.Hint);
        Assert.Equal(new AppSettings { TmdbKey = "old", DefaultPlayerId = "vlc" }, store.Load());
    }

    [AvaloniaFact]
    public async Task PlayerPicker_ListsDetected_AndBrowse()
    {
        _existingFiles.Add(Path.Combine(ProgramFiles, "MPC-HC", "mpc-hc64.exe"));
        _existingFiles.Add(Path.Combine(ProgramFiles, "mpv", "mpv.exe"));
        var store = Store;
        var vm = Create(store);

        await LoadAsync(vm);

        Assert.Equal(["MPC-HC", "mpv"], vm.Players.Select(p => p.Name));
        Assert.Equal("MPC-HC", vm.SelectedPlayer?.Name); // the default when nothing was chosen
        Assert.Equal("Using MPC-HC", vm.InUse);
        Assert.Equal("Other program…", vm.BrowseLabel);

        // Choosing a detected player saves it.
        vm.SelectedPlayer = vm.Players[1];
        Assert.Equal("mpv", store.Load().DefaultPlayerId);
        await Ui.WaitUntil(() => vm.InUse == "Using mpv");

        // Browsing to a program makes it the custom player.
        _existingFiles.Add(@"D:\Tools\Player\fancy.exe");
        _browsed = @"D:\Tools\Player\fancy.exe";
        await vm.BrowsePlayerCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => vm.InUse == "Using fancy");

        var saved = store.Load();
        Assert.Equal(PlayerDetector.CustomId, saved.DefaultPlayerId);
        Assert.Equal(@"D:\Tools\Player\fancy.exe", saved.CustomPlayerPath);
        Assert.Null(vm.SelectedPlayer);
        Assert.Equal(@"D:\Tools\Player\fancy.exe", vm.InUseDetail);
    }

    [AvaloniaFact]
    public async Task PlayerPicker_CancelledBrowse_ChangesNothing()
    {
        _existingFiles.Add(Path.Combine(ProgramFiles, "MPC-HC", "mpc-hc64.exe"));
        var store = Store;
        var vm = Create(store);
        await LoadAsync(vm);

        _browsed = null;
        await vm.BrowsePlayerCommand.ExecuteAsync(null);

        Assert.Null(store.Load().DefaultPlayerId);
        Assert.Equal("Using MPC-HC", vm.InUse);
    }

    [AvaloniaFact]
    public async Task PlayerPicker_NoPlayerFound_SaysSo()
    {
        var vm = Create();

        await LoadAsync(vm);

        Assert.Empty(vm.Players);
        Assert.Null(vm.SelectedPlayer);
        Assert.StartsWith("No player found", vm.InUse);
    }

    [Fact]
    public void KeyGuideClose_SaysDone_OnlyWhileAKeyIsSaved()
    {
        var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.OmdbKey = "omdb";
        Assert.Equal("Skip for now", vm.KeyGuideCloseText); // typed is not saved

        vm.SaveOmdbKeyCommand.Execute(null);

        Assert.Equal("Done", vm.KeyGuideCloseText);
        Assert.Contains(nameof(SettingsViewModel.KeyGuideCloseText), changed);

        vm.OmdbKey = "";
        vm.SaveOmdbKeyCommand.Execute(null);

        Assert.Equal("Skip for now", vm.KeyGuideCloseText);
    }

    [AvaloniaFact]
    public void TheSetupGuideLink_OpensTheGuide_WhereThereIsOne()
    {
        var opened = 0;
        var vm = new SettingsViewModel(Store, Detector, _hub, () => Task.FromResult(_browsed), _opened.Add,
            openKeyGuide: () => opened++);

        Assert.True(vm.CanOpenKeyGuide);
        vm.OpenKeyGuideCommand.Execute(null);

        Assert.Equal(1, opened);
        Assert.False(Create().CanOpenKeyGuide);
    }

    [AvaloniaFact]
    public void SavingAKeyField_AlsoWithTheKeyUnchanged_AsksForTheKeyToBeTriedAgain()
    {
        Store.Save(new AppSettings { TmdbKey = "same", OmdbKey = "same-too" });
        var saved = 0;
        var vm = new SettingsViewModel(Store, Detector, _hub, () => Task.FromResult(_browsed), _opened.Add, keySaved: () => saved++);

        vm.SaveKeyCommand.Execute(null); // a key OMDb or TMDB rejected earlier may work now
        Assert.Equal(1, saved);

        vm.SaveOmdbKeyCommand.Execute(null);
        Assert.Equal(2, saved);
    }
    // ---- A switch whose save failed ----

    private string SettingsFile => Path.Combine(_dir, "settings.json");

    /// <summary>Lets the settings file be read and refuses writes to it, until disposed.</summary>
    private sealed class ReadOnlyFile : IDisposable
    {
        private readonly string _path;

        public ReadOnlyFile(string path)
        {
            _path = path;
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }

        public void Dispose() => File.SetAttributes(_path, FileAttributes.Normal);
    }

    [AvaloniaFact]
    public void ASwitch_WhoseSaveFails_GoesBackOnThePage_WhichSaysSo_UntilASaveWorks()
    {
        var store = Store;
        store.Save(new AppSettings { CheckForUpdates = true });
        var vm = Create(store);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 520, Height = 600, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var toggle = view.FindControl<ToggleSwitch>("UpdateSwitch")!;
            var problem = view.FindControl<TextBlock>("SaveProblemText")!;
            Assert.True(toggle.IsChecked);
            Assert.False(problem.IsVisible);

            using (new ReadOnlyFile(SettingsFile))
            {
                toggle.IsChecked = false;
                Ui.Flush();
            }

            Assert.True(toggle.IsChecked); // the control shows what is saved
            Assert.True(vm.CheckForUpdates);
            Assert.True(store.Load().CheckForUpdates);
            Assert.True(problem.IsVisible);
            Assert.Equal("Couldn't save that change. See the status panel.", problem.Text);
            Assert.StartsWith("Couldn't save settings: ", _hub.Recent[^1].Message);

            toggle.IsChecked = false;
            Ui.Flush();

            Assert.False(store.Load().CheckForUpdates);
            Assert.False(toggle.IsChecked);
            Assert.False(problem.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EverySwitchAndChoice_WhoseSaveFails_GoesBack()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var vm = Create(store);
        var before = Shown(vm);

        using (new ReadOnlyFile(SettingsFile))
        {
            vm.ImdbRatings = !vm.ImdbRatings;
            vm.TmdbRatingsOn = !vm.TmdbRatingsOn;
            vm.ImdbRatingsOn = !vm.ImdbRatingsOn;
            vm.ContinueWatchingRatings = !vm.ContinueWatchingRatings;
            vm.RecentlyAddedRatings = !vm.RecentlyAddedRatings;
            vm.MovieRatings = !vm.MovieRatings;
            vm.ShowsRatings = !vm.ShowsRatings;
            vm.TmdbIconOn = !vm.TmdbIconOn;
            vm.ImdbIconOn = !vm.ImdbIconOn;
            vm.FollowOtherPlayers = !vm.FollowOtherPlayers;
            vm.GrowWithWindow = !vm.GrowWithWindow;
            vm.ScrollLongText = !vm.ScrollLongText;
            vm.LowSpecOn = !vm.LowSpecOn;
            vm.StillMotion = !vm.StillMotion;
            vm.DisableSmoothScrolling = !vm.DisableSmoothScrolling;
            vm.LightPosters = !vm.LightPosters;
            vm.CheckForUpdates = !vm.CheckForUpdates;
            vm.SelectedUiSize = vm.UiSizeOptions.First(o => o != vm.SelectedUiSize);
            vm.SelectedPosterSize = vm.PosterSizeOptions.First(o => o != vm.SelectedPosterSize);
        }

        Assert.Equal(before, Shown(vm));
        Ui.Flush(); // what is told to the controls afterwards ends on the saved values too, and saves nothing
        Assert.Equal(before, Shown(vm));
        Assert.Equal(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" }, store.Load());
        Assert.True(vm.HasSaveProblem);

        static object[] Shown(SettingsViewModel vm) =>
        [
            vm.ImdbRatings, vm.TmdbRatingsOn, vm.ImdbRatingsOn, vm.ContinueWatchingRatings, vm.RecentlyAddedRatings, vm.MovieRatings,
            vm.ShowsRatings, vm.TmdbIconOn, vm.ImdbIconOn, vm.FollowOtherPlayers, vm.GrowWithWindow, vm.ScrollLongText,
            vm.LowSpecOn, vm.StillMotion, vm.DisableSmoothScrolling, vm.LightPosters, vm.CheckForUpdates,
            vm.SelectedUiSize!, vm.SelectedPosterSize!,
        ];
    }

    // A file that can't be read must not come back as defaults on the page.
    [AvaloniaFact]
    public void ASwitch_WhenTheSettingsFileCannotBeRead_GoesBack_AndSaysWhy()
    {
        var store = Store;
        store.Save(new AppSettings { ScrollLongText = false });
        var vm = Create(store);

        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            vm.ScrollLongText = true;
        }

        Ui.Flush();
        Assert.False(vm.ScrollLongText);
        Assert.False(store.Load().ScrollLongText);
        Assert.Equal("Settings weren't saved because they couldn't be read. Restart ReelCabin and try again.", vm.SaveProblem);
    }

    [AvaloniaFact]
    public async Task ChoosingAPlayer_WhoseSaveFails_GoesBackToThePlayerInUse()
    {
        _existingFiles.Add(Path.Combine(ProgramFiles, "MPC-HC", "mpc-hc64.exe"));
        _existingFiles.Add(Path.Combine(ProgramFiles, "mpv", "mpv.exe"));
        var store = Store;
        store.Save(new AppSettings());
        var vm = Create(store);
        await LoadAsync(vm);

        using (new ReadOnlyFile(SettingsFile))
        {
            vm.SelectedPlayer = vm.Players.Single(p => p.Id == "mpv");
        }

        Ui.Flush();
        Assert.Equal("mpc-hc", vm.SelectedPlayer?.Id);
        Assert.Null(store.Load().DefaultPlayerId);
        Assert.True(vm.HasSaveProblem);
    }

    // ---- Trying the follow settings on the player ----

    private SettingsViewModel CreateFollowing(FollowCheck? vlc = null, FollowCheck? mpc = null, List<string>? asked = null) => new(
        Store, Detector, _hub, () => Task.FromResult(_browsed), _opened.Add,
        followChecks: new FollowChecks(
            (port, password, _) =>
            {
                asked?.Add($"vlc {port} {password}");
                return Task.FromResult(vlc);
            },
            (port, _) =>
            {
                asked?.Add($"mpc {port}");
                return Task.FromResult(mpc);
            }));

    [Theory]
    [InlineData(WebProbe.Answered, "Saved. VLC answered on port 9090.")]
    [InlineData(WebProbe.WrongPassword, "Saved. VLC refused the password on port 9090. Enter the Lua password set in VLC.")]
    [InlineData(WebProbe.OtherProgram, "Saved. Another program answered on port 9090. Enter the port set in VLC.")]
    [InlineData(WebProbe.NoAnswer, "Saved. VLC didn't answer on port 9090. Check that its web interface is on and uses this port.")]
    public async Task SaveVlc_WhileVlcRuns_SaysWhatVlcAnswered(WebProbe result, string expected)
    {
        var asked = new List<string>();
        var vm = CreateFollowing(vlc: new FollowCheck("VLC", result), asked: asked);
        vm.VlcPort = "9090";
        vm.VlcPassword = "secret";

        await vm.SaveVlcCommand.ExecuteAsync(null);

        Assert.Equal(["vlc 9090 secret"], asked);
        Assert.Equal(expected, vm.FollowStatus);
    }

    [Fact]
    public async Task SaveMpc_WhileItRuns_SaysWhatItAnswered_ByItsName()
    {
        var asked = new List<string>();
        var vm = CreateFollowing(mpc: new FollowCheck("MPC-BE", WebProbe.NoAnswer), asked: asked);
        vm.MpcPort = "13580";

        await vm.SaveMpcCommand.ExecuteAsync(null);

        Assert.Equal(["mpc 13580"], asked);
        Assert.Equal("Saved. MPC-BE didn't answer on port 13580. Check that its web interface is on and uses this port.", vm.FollowStatus);
    }

    [Fact]
    public async Task SaveFollow_WhileThePlayerIsNotRunning_OnlySaysSaved()
    {
        var vm = CreateFollowing();

        await vm.SaveVlcCommand.ExecuteAsync(null);
        Assert.Equal("Saved", vm.FollowStatus);

        await vm.SaveMpcCommand.ExecuteAsync(null);
        Assert.Equal("Saved", vm.FollowStatus);
    }

    [AvaloniaFact]
    public void TileSize_ExpandsSliderAndPreview_SavesPercentAndResets()
    {
        var store = Store;
        store.Save(new AppSettings { PosterSize = PosterSize.Large });
        var vm = Create(store);
        Assert.Equal(125, vm.TileSizePercent);
        Assert.Equal("125%", vm.TileSizeLabel);
        Assert.False(vm.ShowsTileSize);

        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 900, Height = 800, Content = view };
        window.Show();
        Ui.Flush();
        try
        {
            var toggle = view.FindControl<Button>("TileSizeToggle")!;
            var panel = view.FindControl<StackPanel>("TileSizePanel")!;
            var slider = view.FindControl<Slider>("TileSizeSlider")!;
            var preview = view.FindControl<StackPanel>("TileSizePreview")!;

            Assert.False(panel.IsVisible);
            var boundsBefore = toggle.TranslatePoint(default, window)!.Value;

            toggle.Command!.Execute(null);
            Ui.Flush();

            Assert.True(panel.IsVisible);
            Assert.True(preview.IsEffectivelyVisible);
            Assert.False(preview.IsHitTestVisible);
            Assert.Equal(boundsBefore, toggle.TranslatePoint(default, window)!.Value);

            slider.Value = 130;
            Ui.Flush();
            Assert.Equal(130, store.Load().PosterSizePercent);
            Assert.Equal("130%", vm.TileSizeLabel);
            Assert.True(vm.CanResetTileSize);

            vm.ResetTileSizeCommand.Execute(null);
            Ui.Flush();
            Assert.Equal(100, store.Load().PosterSizePercent);
            Assert.Equal("100%", vm.TileSizeLabel);
            Assert.False(vm.CanResetTileSize);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task SaveFollow_ABadPort_AsksNoPlayer()
    {
        var asked = new List<string>();
        var vm = CreateFollowing(vlc: new FollowCheck("VLC", WebProbe.Answered), asked: asked);
        vm.VlcPort = "abc";

        await vm.SaveVlcCommand.ExecuteAsync(null);

        Assert.Empty(asked);
        Assert.Equal("The port is a number from 1 to 65535.", vm.FollowStatus);
    }

    // The answer is about what was saved, so it must not land on what was typed since.
    [Fact]
    public async Task SaveFollow_AnAnswerThatComesAfterAnEdit_IsNotShown()
    {
        var answer = new TaskCompletionSource<FollowCheck?>();
        var vm = new SettingsViewModel(
            Store, Detector, _hub, () => Task.FromResult(_browsed), _opened.Add,
            followChecks: new FollowChecks((_, _, _) => answer.Task, (_, _) => Task.FromResult<FollowCheck?>(null)));
        var saving = vm.SaveVlcCommand.ExecuteAsync(null);

        vm.VlcPort = "9091";
        answer.SetResult(new FollowCheck("VLC", WebProbe.NoAnswer));
        await saving;

        Assert.Equal("", vm.FollowStatus);
    }

    [Fact]
    public async Task SaveKey_RejectsInvalidFormat_NormalizesBearer_AndReportsAsyncCheck()
    {
        var store = Store;
        var verifiedKeys = new List<string>();
        KeyCheckResult nextResult = new(KeyCheckStatus.Valid);
        var vm = new SettingsViewModel(
            store, Detector, _hub, () => Task.FromResult(_browsed), _opened.Add,
            verifyTmdbKey: (key, _) =>
            {
                verifiedKeys.Add(key);
                return Task.FromResult(nextResult);
            },
            verifyOmdbKey: (key, _) => Task.FromResult(key == "bad" ? new KeyCheckResult(KeyCheckStatus.Rejected) : new KeyCheckResult(KeyCheckStatus.Valid)));

        vm.TmdbKey = "bad key with spaces";
        await vm.SaveKeyCommand.ExecuteAsync(null);
        Assert.Null(store.Load().TmdbKey);
        Assert.Equal("Paste the TMDB API key or read access token on its own.", vm.KeyStatus);
        Assert.Empty(verifiedKeys);

        vm.TmdbKey = "Bearer eyJtoken.part.sig";
        await vm.SaveKeyCommand.ExecuteAsync(null);
        Assert.Equal("eyJtoken.part.sig", store.Load().TmdbKey);
        Assert.Equal(["eyJtoken.part.sig"], verifiedKeys);
        Assert.Equal("Saved and verified", vm.KeyStatus);

        nextResult = new KeyCheckResult(KeyCheckStatus.Suspended);
        vm.TmdbKey = "0123456789abcdef";
        await vm.SaveKeyCommand.ExecuteAsync(null);
        Assert.Equal("Saved, but TMDB suspended this key.", vm.KeyStatus);

        vm.OmdbKey = "bad";
        await vm.SaveOmdbKeyCommand.ExecuteAsync(null);
        Assert.Equal("Saved, but OMDb rejected this key.", vm.OmdbKeyStatus);
    }
}
