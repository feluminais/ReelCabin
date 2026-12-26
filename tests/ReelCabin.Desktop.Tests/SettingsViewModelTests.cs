using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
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

    private SettingsViewModel Create(SettingsStore? store = null, TimeProvider? timeProvider = null, UndoNoticeViewModel? notice = null) => new(
        store ?? Store, Detector, _hub,
        browsePlayer: () => Task.FromResult(_browsed),
        openUrl: _opened.Add,
        timeProvider: timeProvider,
        notice: notice);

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

    [Fact]
    public void TrackPreferences_PutsCommonLanguagesFirst_AndExcludesRussian()
    {
        var model = Create();
        var audioCodes = model.TrackPreferences.AudioOptions.Select(o => o.Code).ToList();
        var subtitleCodes = model.TrackPreferences.SubtitleOptions.Select(o => o.Code).ToList();

        Assert.Equal([null, "en", "uk", "es", "fr", "de"], audioCodes[..6]);
        Assert.Equal([null, PlaybackTracks.Off, PlaybackTracks.On, "en", "uk", "es"], subtitleCodes[..6]);
        Assert.DoesNotContain("ru", audioCodes, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ru", subtitleCodes, StringComparer.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task PlaybackDefaults_AreEditableInTheSettingsView()
    {
        _existingFiles.Add(Path.Combine(ProgramFiles, "MPC-HC", "mpc-hc64.exe"));
        var model = Create();
        await LoadAsync(model);
        var view = new SettingsView { DataContext = model };
        var window = new Window { Width = 680, Height = 720, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var tracks = view.GetVisualDescendants().OfType<TrackPreferencesView>().Single();
            view.FindControl<StackPanel>("PlaybackSection")!.BringIntoView();
            Ui.Flush();
            var pickers = tracks.GetVisualDescendants().OfType<ComboBox>().ToArray();
            var labels = tracks.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
            Assert.Equal(2, pickers.Length);
            Assert.Equal(2, labels.Length);
            for (var index = 0; index < pickers.Length; index++)
            {
                var labelBottom = labels[index].TranslatePoint(new Point(0, labels[index].Bounds.Height), tracks)!.Value.Y;
                var pickerTop = pickers[index].TranslatePoint(default, tracks)!.Value.Y;
                Assert.True(pickerTop - labelBottom >= 8, $"{labels[index].Text} needs space above its picker.");
            }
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
        store.Save(new AppSettings { RatingSource = RatingSource.Tmdb, OmdbKey = "abc" });
        var changes = 0;
        store.Changed += _ => changes++;

        var vm = Create(store);

        Assert.True(vm.TmdbRatingsFirst);
        Assert.Equal("abc", vm.OmdbKey);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void TurningOnTmdbRatingsFirst_SavesWhichRatingIsShownFirst()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ShowOmdbKey); // the OMDb key is there with or without the choice
        Assert.False(vm.TmdbRatingsFirst); // IMDb leads by default

        vm.TmdbRatingsFirst = true;

        Assert.Equal(RatingSource.Tmdb, store.Load().RatingSource);

        vm.TmdbRatingsFirst = false;

        Assert.Equal(RatingSource.Imdb, store.Load().RatingSource);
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
    public void KeepAwake_IsForStreamsByDefault_AndEachCaseSavesOnItsOwn_UntilAReset()
    {
        var store = Store;
        var vm = Create(store);
        Assert.Equal((true, false, false, false), Shown(vm));

        vm.AwakeWhileSharing = true;
        Assert.Equal(new KeepAwakeSettings { Sharing = true }, store.Load().KeepAwake);
        vm.AwakeWhilePlaying = true;
        Assert.Equal(new KeepAwakeSettings { Sharing = true, Playback = true }, store.Load().KeepAwake);
        vm.AwakeWhileOpen = true;
        vm.AwakeWhileStreaming = false;
        Assert.Equal(
            new KeepAwakeSettings { Streaming = false, Sharing = true, Playback = true, AppOpen = true }, store.Load().KeepAwake);
        Assert.Equal((false, true, true, true), Shown(Create(store)));
        Assert.Equal(1, vm.ModifiedCount);

        vm.ResetToDefaultsCommand.Execute(null);

        Assert.Equal(new KeepAwakeSettings(), store.Load().KeepAwake);
        Assert.Equal((true, false, false, false), Shown(vm));
        Assert.Equal(0, vm.ModifiedCount);

        static (bool, bool, bool, bool) Shown(SettingsViewModel vm) =>
            (vm.AwakeWhileStreaming, vm.AwakeWhileSharing, vm.AwakeWhilePlaying, vm.AwakeWhileOpen);
    }

    [AvaloniaFact]
    public void Shortcuts_StartFolded_ListEveryGroupWhenOpened_AndOpenWhenFoundByTheSearch()
    {
        var vm = Create();
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            Ui.Flush();
            var body = view.FindControl<ItemsControl>("ShortcutsBody")!;
            Assert.False(body.IsVisible);

            vm.ToggleShortcutsCommand.Execute(null);
            Ui.Flush();
            var section = view.FindControl<StackPanel>("ShortcutsSection")!;
            var caps = section.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("kbd"))
                .Select(b => ((TextBlock)b.Child!).Text);
            Assert.Equal(Shortcuts.Groups.SelectMany(g => g.Shortcuts).SelectMany(s => s.Keys).Select(k => k.Text), caps);

            vm.ToggleShortcutsCommand.Execute(null);
            vm.FilterQuery = "shortcuts";
            Assert.Equal([SettingsSectionId.Shortcuts], vm.OutlineItems.Where(i => i.IsVisible).Select(i => i.Id));
            Assert.False(view.FindControl<Border>("RuleBeforeShortcuts")!.IsVisible);
            Assert.True(vm.ShowsShortcuts);
        }
        finally
        {
            window.Close();
        }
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
        store.Save(new AppSettings { Ratings = new RatingVisibility { TmdbIcon = false, ColoredIcons = true } });
        var vm = Create(store);
        Assert.Equal((false, true, true), (vm.TmdbIconOn, vm.ImdbIconOn, vm.ColoredIconsOn));

        vm.TmdbIconOn = true;
        vm.ImdbIconOn = false;
        vm.ColoredIconsOn = false;

        Assert.Equal(new RatingVisibility { ImdbIcon = false, ColoredIcons = false }, store.Load().Ratings);
    }

    [Fact]
    public void TheIconSwitchesOutsideCards_SaveTheirOwnValues_AndStartFromTheCardsOnes()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb", Ratings = new RatingVisibility { TmdbIcon = false } });
        var vm = Create(store);
        Assert.False(vm.PageTmdbIconOn); // saved before pages had their own switch

        vm.PageTmdbIconOn = true;
        vm.PageImdbIconOn = false;

        var saved = store.Load().Ratings;
        Assert.Equal((false, true), (saved.TmdbIcon, saved.ImdbIcon));
        Assert.Equal((true, false), (saved.PagesShowTmdbIcon, saved.PagesShowImdbIcon));
    }

    [Fact]
    public void ColoredIconsSwitch_HidesOnlyWhenNoRatingAnywhereHasAnIcon()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var vm = Create(store);
        vm.TmdbIconOn = false;
        vm.ImdbIconOn = false;
        Assert.True(vm.ShowColoredIconsSwitch); // outside cards the icons are still on

        vm.PageTmdbIconOn = false;
        vm.ImdbRatingsOn = false; // its icon is on, but no IMDb rating shows outside cards
        Assert.False(vm.ShowColoredIconsSwitch);

        vm.ImdbIconOn = true;
        Assert.True(vm.ShowColoredIconsSwitch);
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

        vm.TmdbRatingsOn = false; // outside cards: those have their own icon switches
        Assert.Equal((true, true), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
        Assert.Equal((false, true), (vm.ShowPageTmdbIconSwitch, vm.ShowPageImdbIconSwitch));
        Assert.Contains(nameof(vm.ShowPageTmdbIconSwitch), told);
        vm.CardTmdbOn = false;
        Assert.Equal((false, true), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
        vm.CardImdbOn = false;
        Assert.Equal((false, false), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
        Assert.Contains(nameof(vm.ShowTmdbIconSwitch), told);
        Assert.Contains(nameof(vm.ShowImdbIconSwitch), told);

        vm.OmdbKey = "";
        vm.SaveOmdbKeyCommand.Execute(null);
        Assert.Equal((true, false), (vm.ShowTmdbIconSwitch, vm.ShowImdbIconSwitch));
    }

    [Fact]
    public void TheRatingOrder_IsAChoiceOnlyWhileBothSourcesAreOnSomewhere()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var vm = Create(store);
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.True(vm.ShowRatingOrder);

        vm.ImdbRatingsOn = false;
        Assert.True(vm.ShowRatingOrder); // cards still show both
        vm.CardImdbOn = false;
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
    public void EditingTheOmdbKey_ReplacesItsStatus()
    {
        var vm = Create();
        vm.OmdbKey = "abc";
        vm.SaveOmdbKeyCommand.Execute(null);

        vm.OmdbKey = "abcd";

        Assert.Equal("Not saved", vm.OmdbKeyStatus);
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
        store.Save(new AppSettings { UiSizePercent = 130, PosterSizePercent = 125, GrowWithWindow = false });
        var changes = 0;
        store.Changed += _ => changes++;

        var vm = Create(store);

        Assert.Equal(130, vm.SelectedUiSize?.Percent);
        Assert.Equal(125, vm.TileSizePercent);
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
        vm.TileSizePercent = 80;
        vm.GrowWithWindow = false;
        vm.FollowOtherPlayers = false;

        var saved = Store.Load();
        Assert.Equal(115, saved.UiSizePercent);
        Assert.Equal(80, saved.PosterSizePercent);
        Assert.False(saved.GrowWithWindow);
        Assert.False(saved.FollowOtherPlayers);
    }

    [Fact]
    public void TheBuiltInPlayersChoices_AreSaved_CountedAndReset()
    {
        var store = Store;
        var vm = Create(store);
        var modified = vm.ModifiedCount;
        Assert.True(vm.EndsAtCredits);
        Assert.Equal("10 seconds", vm.SelectedSkip?.Label);
        Assert.Equal(["5 seconds", "10 seconds", "15 seconds", "30 seconds"], vm.SkipOptions.Select(o => o.Label));
        Assert.False(vm.ShowQuality); // the films are on this PC

        Assert.True(vm.ChatBubbles);
        vm.ChatBubbles = false;
        Assert.False(store.Load().ChatBubbles);
        Assert.Equal(modified + 1, vm.ModifiedCount);

        vm.EndsAtCredits = false;
        vm.SelectedSkip = vm.SkipOptions[3];
        Assert.Equal((false, 30), (store.Load().Player.EndsAtCredits, store.Load().Player.SkipSeconds));
        Assert.Equal(modified + 1, vm.ModifiedCount);
        vm.FilterQuery = "Skip length";
        Assert.True(vm.ShowPlaybackSection);

        // Its volume isn't a choice of this page.
        store.Update(s => s with { Player = s.Player with { Volume = 40 } });
        vm.ResetToDefaultsCommand.Execute(null);
        Assert.Equal(new PlayerSettings { Volume = 40 }, store.Load().Player);
        Assert.Equal((true, 10, true), (vm.EndsAtCredits, vm.SelectedSkip!.Seconds, vm.ChatBubbles));
        Assert.True(store.Load().ChatBubbles);
    }

    [AvaloniaFact]
    public async Task TheEndTimeSwitchedInThePlayer_ShowsWhenThePageOpens()
    {
        var store = Store;
        var vm = Create(store);
        store.Update(s => s with { Player = s.Player with { EndsAtCredits = false } });
        vm.Opened();
        Assert.False(vm.EndsAtCredits);
        await LoadAsync(vm);
    }

    [Fact]
    public void DetectingCredits_IsOnByDefault_Saves_IsFoundBySearch_AndResets()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ShowFindCredits);
        Assert.True(vm.FindCredits);
        var modified = vm.ModifiedCount;

        vm.FindCredits = false;
        Assert.False(store.Load().FindCredits);
        Assert.False(Create(store).FindCredits);
        Assert.Equal(modified + 1, vm.ModifiedCount);
        vm.FilterQuery = vm.FindCreditsLabel;
        Assert.True(vm.ShowPlaybackSection);
        vm.FilterQuery = "";

        vm.ResetToDefaultsCommand.Execute(null);
        Assert.True(store.Load().FindCredits);
        Assert.True(vm.FindCredits);
    }

    [Fact]
    public void ArchivingDeletedTitles_IsOnByDefault_Saves_AndResets()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ShowArchiveSection);
        Assert.True(vm.ArchiveDeleted);
        var modified = vm.ModifiedCount;

        vm.ArchiveDeleted = false;
        Assert.False(store.Load().ArchiveDeleted);
        Assert.False(Create(store).ArchiveDeleted);
        Assert.Equal(modified + 1, vm.ModifiedCount);

        vm.ResetToDefaultsCommand.Execute(null);
        Assert.True(store.Load().ArchiveDeleted);
        Assert.True(vm.ArchiveDeleted);
    }

    [Fact]
    public void Saved_Removal_DefaultsToNever_SavesEachKind_AndResets()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ShowSavedSection);
        Assert.Equal(SavedRemoval.Never, vm.SelectedMovieRemoval!.Value);
        Assert.Equal(SavedRemoval.Never, vm.SelectedShowRemoval!.Value);

        vm.SelectedShowRemoval = vm.SavedRemovalOptions.Single(o => o.Value == SavedRemoval.Watched);
        Assert.Equal(new SavedRemovalSettings { Shows = SavedRemoval.Watched }, store.Load().Saved);
        Assert.Equal("When watched", Create(store).SelectedShowRemoval!.Label);
        Assert.True(vm.ModifiedCount > 0);

        vm.FilterQuery = "watchlist";
        Assert.True(vm.ShowSavedSection);
        Assert.False(vm.ShowDisplaySection);
        vm.ClearFilterCommand.Execute(null);

        vm.ResetToDefaultsCommand.Execute(null);
        Assert.Equal(new SavedRemovalSettings(), store.Load().Saved);
        Assert.Equal(SavedRemoval.Never, vm.SelectedShowRemoval!.Value);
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
        Assert.Empty(vm.PlayerStatus);
        Assert.Equal("Other program…", vm.BrowseLabel);

        // Choosing a detected player saves it.
        vm.SelectedPlayer = vm.Players[1];
        Assert.Equal("mpv", store.Load().DefaultPlayerId);
        await Ui.WaitUntil(() => vm.InUseDetail == Path.Combine(ProgramFiles, "mpv", "mpv.exe"));
        Assert.Empty(vm.PlayerStatus);

        // Browsing to a program makes it the custom player.
        _existingFiles.Add(@"D:\Tools\Player\fancy.exe");
        _browsed = @"D:\Tools\Player\fancy.exe";
        await vm.BrowsePlayerCommand.ExecuteAsync(null);
        Assert.Equal("fancy", vm.PlayerStatus);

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
        Assert.Equal("MPC-HC", vm.SelectedPlayer?.Name);
        Assert.Empty(vm.PlayerStatus);
    }

    [AvaloniaFact]
    public async Task PlayerPicker_NoPlayerFound_SaysSo()
    {
        var vm = Create();

        await LoadAsync(vm);

        Assert.Empty(vm.Players);
        Assert.Null(vm.SelectedPlayer);
        Assert.StartsWith("No player found", vm.PlayerStatus);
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
            vm.TmdbRatingsFirst = !vm.TmdbRatingsFirst;
            vm.TmdbRatingsOn = !vm.TmdbRatingsOn;
            vm.ImdbRatingsOn = !vm.ImdbRatingsOn;
            vm.ContinueWatchingRatings = !vm.ContinueWatchingRatings;
            vm.RecentlyAddedRatings = !vm.RecentlyAddedRatings;
            vm.MovieRatings = !vm.MovieRatings;
            vm.ShowsRatings = !vm.ShowsRatings;
            vm.TmdbIconOn = !vm.TmdbIconOn;
            vm.ImdbIconOn = !vm.ImdbIconOn;
            vm.FindCredits = !vm.FindCredits;
            vm.FollowOtherPlayers = !vm.FollowOtherPlayers;
            vm.GrowWithWindow = !vm.GrowWithWindow;
            vm.ScrollLongText = !vm.ScrollLongText;
            vm.LowSpecOn = !vm.LowSpecOn;
            vm.StillMotion = !vm.StillMotion;
            vm.DisableSmoothScrolling = !vm.DisableSmoothScrolling;
            vm.LightPosters = !vm.LightPosters;
            vm.AwakeWhileStreaming = !vm.AwakeWhileStreaming;
            vm.AwakeWhileSharing = !vm.AwakeWhileSharing;
            vm.AwakeWhilePlaying = !vm.AwakeWhilePlaying;
            vm.AwakeWhileOpen = !vm.AwakeWhileOpen;
            vm.CheckForUpdates = !vm.CheckForUpdates;
            vm.SelectedUiSize = vm.UiSizeOptions.First(o => o != vm.SelectedUiSize);
            vm.TileSizePercent = 80;
        }

        Assert.Equal(before, Shown(vm));
        Ui.Flush(); // what is told to the controls afterwards ends on the saved values too, and saves nothing
        Assert.Equal(before, Shown(vm));
        Assert.Equal(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" }, store.Load());
        Assert.True(vm.HasSaveProblem);

        static object[] Shown(SettingsViewModel vm) =>
        [
            vm.TmdbRatingsFirst, vm.TmdbRatingsOn, vm.ImdbRatingsOn, vm.ContinueWatchingRatings, vm.RecentlyAddedRatings, vm.MovieRatings,
            vm.ShowsRatings, vm.TmdbIconOn, vm.ImdbIconOn, vm.FindCredits, vm.FollowOtherPlayers, vm.GrowWithWindow, vm.ScrollLongText,
            vm.LowSpecOn, vm.StillMotion, vm.DisableSmoothScrolling, vm.LightPosters, vm.CheckForUpdates,
            vm.AwakeWhileStreaming, vm.AwakeWhileSharing, vm.AwakeWhilePlaying, vm.AwakeWhileOpen,
            vm.SelectedUiSize!, vm.TileSizePercent,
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
    public void TileSize_ShowsSliderAndLivePreview_SavesPercentAndResets()
    {
        var store = Store;
        store.Save(new AppSettings { PosterSizePercent = 125 });
        var vm = Create(store);
        Assert.Equal(125, vm.TileSizePercent);
        Assert.Equal("125%", vm.TileSizeLabel);

        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 800, Content = view };
        window.Show();
        Ui.Flush();
        try
        {
            var slider = view.FindControl<Slider>("TileSizeSlider")!;
            var preview = view.FindControl<StackPanel>("TitleCardPreview")!;
            var showButton = view.FindControl<Button>("PreviewShowButton")!;

            Assert.True(preview.IsEffectivelyVisible);
            Assert.False(preview.IsHitTestVisible);
            Assert.True(vm.IsPreviewMovie);
            Assert.Contains("2h 19m", vm.PreviewCardSubtitle);

            showButton.Command!.Execute(showButton.CommandParameter);
            Ui.Flush();
            Assert.True(vm.IsPreviewShow);
            Assert.DoesNotContain("episodes", vm.PreviewCardSubtitle);

            vm.ShowSeriesEpisodeCounts = true;
            Ui.Flush();
            Assert.Contains("16 episodes", vm.PreviewCardSubtitle);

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

    [Fact]
    public void FilterAndResetToDefaults_MatchSections_AndPreserveKeys()
    {
        var store = Store;
        store.Save(new AppSettings
        {
            TmdbKey = "keep-tmdb",
            OmdbKey = "keep-omdb",
            ThemeId = Appearance.StarPlatinumId,
            UiSizePercent = 115,
            GrowWithWindow = false,
            RatingSource = RatingSource.Tmdb,
            Ratings = new RatingVisibility { ColoredIcons = true, ShowVoteCounts = true },
            LowSpec = new LowSpecSettings { On = true },
        });
        var vm = Create(store);

        Assert.True(vm.ShowDisplaySection);
        Assert.True(vm.ShowPerformanceSection);
        Assert.True(vm.ModifiedCount >= 3);
        Assert.True(vm.CanResetToDefaults);

        vm.FilterQuery = "color icons";
        Assert.True(vm.ShowRatingsSection);
        Assert.False(vm.ShowTitleCardsSection);
        Assert.False(vm.ShowDisplaySection);
        Assert.False(vm.ShowAboutSection);
        Assert.Single(vm.OutlineItems, i => i.IsVisible);

        vm.FilterQuery = "zzzz-no-such-setting";
        Assert.True(vm.ShowNoMatches);
        Assert.DoesNotContain(vm.OutlineItems, i => i.IsVisible);

        vm.ClearFilterCommand.Execute(null);
        Assert.False(vm.ShowNoMatches);

        vm.Reveal(SettingsPart.TmdbKey);
        Assert.Equal("", vm.FilterQuery);
        Assert.True(vm.ShowKeysSection);
        Assert.True(vm.ShowsKeys);

        vm.ResetToDefaultsCommand.Execute(null);
        Assert.Equal(0, vm.ModifiedCount);
        Assert.False(vm.CanResetToDefaults);
        Assert.Equal(Appearance.DefaultId, vm.SelectedTheme!.Id);
        Assert.Equal(100, vm.SelectedUiSize!.Percent);
        Assert.True(vm.GrowWithWindow);
        Assert.False(vm.TmdbRatingsFirst);
        Assert.False(vm.TmdbRatingsOn);
        Assert.True(vm.ImdbRatingsOn);
        Assert.False(vm.ColoredIconsOn);
        Assert.False(vm.ShowVoteCounts);
        Assert.False(vm.LowSpecOn);

        var reloaded = store.Load();
        Assert.Equal("keep-tmdb", reloaded.TmdbKey);
        Assert.Equal("keep-omdb", reloaded.OmdbKey);
        Assert.Equal(new AppSettings
        {
            TmdbKey = "keep-tmdb",
            OmdbKey = "keep-omdb",
            Ratings = new RatingVisibility { Tmdb = false, Imdb = true, CardTmdb = false, CardImdb = true },
        }, reloaded);
    }

    [Fact]
    public async Task UndoingAReset_PutsEveryChoiceBack()
    {
        var store = Store;
        store.Save(new AppSettings
        {
            TmdbKey = "tmdb",
            ThemeId = Appearance.StarPlatinumId,
            PosterSizePercent = 120,
            CollectionTiles = new CollectionLook { Color = "#3A7D44" },
            PlaybackTracks = new PlaybackTracks("uk", PlaybackTracks.Off),
            VlcWebPort = 9000,
            VlcWebPassword = "secret",
            DefaultPlayerId = PlayerDetector.CustomId,
            CustomPlayerPath = @"C:\Tools\player.exe",
        });
        var before = store.Load();
        var notice = new UndoNoticeViewModel();
        var vm = Create(store, notice: notice);

        vm.ResetToDefaultsCommand.Execute(null);
        Assert.Null(store.Load().VlcWebPassword);
        Assert.Equal("Settings reset", notice.Text);

        await notice.UndoCommand.ExecuteAsync(null);

        Assert.Equal(before, store.Load());
        Assert.Equal(Appearance.StarPlatinumId, vm.SelectedTheme!.Id);
        Assert.Equal(120, vm.TileSizePercent);
        Assert.Equal("uk", vm.TrackPreferences.Audio!.Code);
        Assert.Equal(("9000", "secret"), (vm.VlcPort, vm.VlcPassword));
        Assert.True(vm.CanResetToDefaults);
    }

    [Fact]
    public void AKeyBoxThatDiffersFromTheSavedKey_SaysNotSaved()
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var vm = Create(store);
        Assert.Equal(("", ""), (vm.KeyStatus, vm.OmdbKeyStatus));

        vm.TmdbKey = "tmdb2";
        vm.OmdbKey = "";
        Assert.Equal(("Not saved", "Not saved"), (vm.KeyStatus, vm.OmdbKeyStatus));

        vm.TmdbKey = "tmdb ";
        vm.OmdbKey = "omdb";
        Assert.Equal(("", ""), (vm.KeyStatus, vm.OmdbKeyStatus));
    }

    [Fact]
    public void TypingAKey_KeepsTheOutline()
    {
        var vm = Create();
        var outline = vm.VisibleOutlineItems;

        vm.TmdbKey = "a";
        vm.MpcPort = "1357";

        Assert.Same(outline, vm.VisibleOutlineItems);
    }

    [Theory]
    [InlineData(null, null, false, false, false)]
    [InlineData("tmdb", null, false, true, false)]
    [InlineData(null, "omdb", false, false, true)]
    [InlineData(null, null, true, false, true)]
    [InlineData("tmdb", "omdb", false, false, true)]
    [InlineData("tmdb", null, true, false, true)]
    public void ResetToDefaults_TurnsOnRatingSources_OnlyForConfiguredKeys_PreferringImdb(
        string? tmdbKey, string? omdbKey, bool imdbData, bool expectedTmdb, bool expectedImdb)
    {
        var store = Store;
        store.Save(new AppSettings
        {
            TmdbKey = tmdbKey,
            OmdbKey = omdbKey,
            ImdbData = imdbData,
            ThemeId = Appearance.StarPlatinumId,
            Ratings = new RatingVisibility { Tmdb = !expectedTmdb, Imdb = !expectedImdb },
        });
        var vm = Create(store);

        Assert.True(vm.CanResetToDefaults);
        vm.ResetToDefaultsCommand.Execute(null);

        Assert.Equal(expectedTmdb, vm.TmdbRatingsOn);
        Assert.Equal(expectedImdb, vm.ImdbRatingsOn);
        Assert.False(vm.CanResetToDefaults);

        var saved = store.Load();
        Assert.Equal(expectedTmdb, saved.Ratings.Tmdb);
        Assert.Equal(expectedImdb, saved.Ratings.Imdb);
    }

    [Fact]
    public void FoldingDefaults_KeepSetupBlocksCompactOnceConfigured_AndAutoOpenOnSearch()
    {
        var unconfigured = Create();
        Assert.True(unconfigured.ShowsKeys);
        Assert.False(unconfigured.ShowsOtherPlayersDetails);
        Assert.Equal("On", unconfigured.OtherPlayersSummary);

        var store = Store;
        store.Save(new AppSettings { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var configured = Create(store);
        Assert.False(configured.ShowsKeys);
        Assert.False(configured.ShowsOtherPlayersDetails);

        configured.FilterQuery = "vlc";
        Assert.True(configured.ShowPlaybackSection);
        Assert.True(configured.ShowsOtherPlayersDetails);

        configured.FilterQuery = "tmdb key";
        Assert.True(configured.ShowKeysSection);
        Assert.True(configured.ShowsKeys);
    }

    [AvaloniaFact]
    public void SavingAKey_ChangesWhatTheSourcesSayTheyAdd()
    {
        var vm = Create(Store);
        Assert.StartsWith("Would add titles", vm.OmdbAdds, StringComparison.Ordinal);

        vm.TmdbKey = "tmdb";
        vm.SaveKeyCommand.Execute(null);

        Assert.StartsWith("Adds titles", vm.TmdbAdds, StringComparison.Ordinal);
        Assert.Equal("Would add IMDb ratings, Rotten Tomatoes and Metacritic, awards", vm.OmdbAdds);
    }

    [AvaloniaFact]
    public void Wikidata_IsSavedWhenSwitched_AndOfferedOnlyWhileItHasSomethingToAdd()
    {
        var store = Store;
        var vm = Create(store);
        Assert.True(vm.ShowWikidata);
        Assert.False(store.Load().Wikidata);

        vm.Wikidata = true;
        Assert.True(store.Load().Wikidata);
        Assert.Equal("Adds titles, cast, descriptions", vm.WikidataAdds);

        vm.TmdbKey = "tmdb";
        vm.SaveKeyCommand.Execute(null);
        Assert.True(vm.ShowWikidata); // on, so it can be switched off
        Assert.Equal("Fills gaps in titles from the other sources", vm.WikidataAdds);

        vm.Wikidata = false;
        Assert.False(store.Load().Wikidata);
        Assert.False(vm.ShowWikidata);
    }

    [AvaloniaTheory]
    [InlineData("none", null, null)]
    [InlineData("tmdb", "tmdb", null)]
    [InlineData("both", "tmdb", "omdb")]
    [InlineData("wikidata", null, null)]
    public void TheSources_AreListedWithWhatEachAdds(string name, string? tmdb, string? omdb)
    {
        var store = Store;
        store.Save(new AppSettings { TmdbKey = tmdb, OmdbKey = omdb, Wikidata = name == "wikidata" });
        var vm = Create(store);
        vm.ShowsKeys = true;
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 900, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            view.FindControl<StackPanel>("KeysSection")!.BringIntoView();
            Ui.Flush();
            window.UpdateLayout();
            Frames.Save(window, $"settings-sources-{name}");

            var body = view.FindControl<StackPanel>("KeysBody")!;
            Assert.True(body.Children.IndexOf(view.FindControl<StackPanel>("TmdbKeyPart")!) < body.Children.IndexOf(view.FindControl<StackPanel>("OmdbKeyPart")!));
            var texts = body.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains(vm.TmdbAdds, texts);
            Assert.Contains(vm.OmdbAdds, texts);
            Assert.Empty(Overflow.In(body));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsView_HasExpectedSectionOrder_ScaledPreviewMark_AndInlineOutline()
    {
        var store = Store;
        store.Save(new AppSettings { ThemeId = Appearance.StarPlatinumId, LowSpec = new LowSpecSettings { On = true } });
        var vm = Create(store);
        Assert.Equal(
            [
                SettingsSectionId.Display,
                SettingsSectionId.Playback,
                SettingsSectionId.TitleCards,
                SettingsSectionId.TitlePage,
                SettingsSectionId.Ratings,
                SettingsSectionId.AntiSpoiler,
                SettingsSectionId.Saved,
                SettingsSectionId.Archive,
                SettingsSectionId.Performance,
                SettingsSectionId.Account,
                SettingsSectionId.Keys,
                SettingsSectionId.EditedRatings,
                SettingsSectionId.Shortcuts,
                SettingsSectionId.About,
            ],
            vm.OutlineItems.Select(i => i.Id).ToArray());

        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 760, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var sections = view.FindControl<StackPanel>("SectionsPanel")!;
            var display = view.FindControl<StackPanel>("DisplaySection")!;
            var outline = view.FindControl<Border>("OutlineRail")!;
            var mark = view.FindControl<Viewbox>("PreviewMark")!;
            var labelClips = outline.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("outlineLabelClip")).ToList();

            var titleCards = view.FindControl<StackPanel>("TitleCardsSection")!;
            var keys = view.FindControl<StackPanel>("KeysSection")!;
            var edited = view.FindControl<StackPanel>("EditedRatingsSection")!;
            var about = view.FindControl<StackPanel>("AboutSection")!;
            var tmdbLogo = view.FindControl<Avalonia.Controls.Shapes.Path>("TmdbLogo")!; // TMDB's own drawing, not stretched
            Assert.Equal(273.42 / 35.52, tmdbLogo.Bounds.Width / tmdbLogo.Bounds.Height, 0.1);
            var keysHeading = view.FindControl<Button>("KeysHeading")!;
            var headingContent = Assert.IsType<StackPanel>(keysHeading.Content);
            Assert.Equal("Sources", Assert.Single(headingContent.Children.OfType<TextBlock>()).Text);
            Assert.True(sections.Children.IndexOf(titleCards) < sections.Children.IndexOf(keys));
            Assert.True(sections.Children.IndexOf(keys) < sections.Children.IndexOf(edited));
            Assert.True(sections.Children.IndexOf(edited) < sections.Children.IndexOf(about));
            Assert.Contains(titleCards.GetVisualDescendants().OfType<ToggleSwitch>(), toggle => toggle.Name == "MovieRatingsSwitch");
            Assert.Contains(titleCards.GetVisualDescendants().OfType<ToggleSwitch>(), toggle => toggle.Name == "CardImdbRatingsSwitch");
            Assert.Contains(titleCards.GetVisualDescendants().OfType<ToggleSwitch>(), toggle => toggle.Name == "CardTmdbRatingsSwitch");
            var ratings = view.FindControl<StackPanel>("RatingsSection")!;
            var titlePage = view.FindControl<TitlePageFieldsPanel>("TitlePageSection")!;
            Assert.Equal(sections.Children.IndexOf(titleCards) + 2, sections.Children.IndexOf(titlePage)); // the rule between them
            Assert.Equal(sections.Children.IndexOf(titlePage) + 2, sections.Children.IndexOf(ratings));
            Assert.Contains(ratings.GetVisualDescendants().OfType<ToggleSwitch>(), toggle => toggle.Name == "ImdbRatingsOnSwitch");
            Assert.Contains(ratings.GetVisualDescendants().OfType<ToggleSwitch>(), toggle => toggle.Name == "TmdbRatingsSwitch");
            Assert.Contains(ratings.GetVisualDescendants().OfType<ComboBox>(), combo => combo.Name == "GridSourceBox");
            Assert.DoesNotContain(titleCards.GetVisualDescendants().OfType<ComboBox>(), combo => combo.Name == "GridSourceBox");

            Assert.True(outline.IsVisible);
            Assert.DoesNotContain("expanded", outline.Classes);
            Assert.NotEmpty(labelClips);
            Assert.All(labelClips, clip => Assert.False(clip.IsHitTestVisible));
            Assert.Contains(view.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text == "Title cards" && !t.IsTabStop);

            // Display places Theme first, then UI size with Grow right below it.
            var themePos = view.FindControl<ItemsControl>("ThemePicker")!.TranslatePoint(default, display)!.Value.Y;
            var uiSizePos = view.FindControl<ItemsControl>("UiSizePicker")!.TranslatePoint(default, display)!.Value.Y;
            var growPos = display.GetVisualDescendants().OfType<CheckBox>().Single().TranslatePoint(default, display)!.Value.Y;
            Assert.True(themePos < uiSizePos && uiSizePos < growPos);
            Capture(window, "settings-theme-strip");

            // Preview card placeholder icon scales proportionally with PosterWidth.
            var resources = Application.Current!.Resources;
            var oldWidth = resources["PosterWidth"];
            var oldHeight = resources["PosterHeight"];
            try
            {
                resources["PosterWidth"] = 140.0;
                resources["PosterHeight"] = 210.0;
                Ui.Flush();
                window.UpdateLayout();
                var smallMarkWidth = mark.Bounds.Width;

                resources["PosterWidth"] = 240.0;
                resources["PosterHeight"] = 360.0;
                Ui.Flush();
                window.UpdateLayout();
                Assert.True(mark.Bounds.Width > smallMarkWidth);
            }
            finally
            {
                resources["PosterWidth"] = oldWidth;
                resources["PosterHeight"] = oldHeight;
            }

            AssertCleanRules(sections);

            Assert.Contains(view.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), p => p.Classes.Contains("sectionIcon"));

            // Filtering to non-adjacent sections must keep exactly one hairline rule between them.
            vm.FilterQuery = "recently added";
            Assert.True(vm.ShowTitleCardsSection);
            Assert.False(vm.ShowPlaybackSection);
            vm.FilterQuery = "ratings";
            Ui.Flush();
            window.UpdateLayout();
            AssertCleanRules(sections);
            vm.ClearFilterCommand.Execute(null);
            Ui.Flush();
            window.UpdateLayout();

            // Very narrow window hides the right-edge tick rail.
            window.Width = 460;
            Ui.Flush();
            window.UpdateLayout();
            Assert.False(outline.IsVisible);

            // Normal window brings it back. Empty filter hides it cleanly.
            window.Width = 1040;
            vm.FilterQuery = "no-match-here";
            Ui.Flush();
            window.UpdateLayout();
            Assert.False(outline.IsVisible);
            AssertCleanRules(sections);

            if (Environment.GetEnvironmentVariable("REELCABIN_TRACK_PREVIEW") is not null)
            {
                vm.ClearFilterCommand.Execute(null);
                Ui.Flush();
                window.UpdateLayout();
                vm.JumpToSectionCommand.Execute(vm.VisibleOutlineItems.Single(i => i.Id == SettingsSectionId.TitleCards));
                Ui.Flush();
                Capture(window, "settings-title-cards");
            }
        }
        finally
        {
            window.Close();
        }

        static void AssertCleanRules(StackPanel panel)
        {
            var visible = panel.Children.Where(c => c.IsVisible).ToList();
            if (visible.Count == 0) return;
            Assert.False(IsRule(visible[0]), "Leading hairline rule should not be visible.");
            Assert.False(IsRule(visible[^1]), "Trailing hairline rule should not be visible.");
            for (var i = 1; i < visible.Count; i++)
                Assert.False(IsRule(visible[i - 1]) && IsRule(visible[i]), "Two hairline rules met back to back.");
        }

        static bool IsRule(Control c) => c is Border b && b.Classes.Contains("rule");
    }

    [AvaloniaFact]
    public void OutlineRail_ClosesOnPointerExitEvenAfterClickingCategoryFocusedButton()
    {
        var store = Store;
        var vm = Create(store);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 760, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var outline = view.FindControl<Border>("OutlineRail")!;
            var railPoint = outline.TranslatePoint(new Avalonia.Point(outline.Bounds.Width / 2, outline.Bounds.Height / 2), window)!.Value;

            // Moving onto OutlineRail expands it.
            window.MouseMove(railPoint);
            Ui.Flush();
            window.UpdateLayout();
            Assert.Contains("expanded", outline.Classes);

            // Clicking a category button focuses it inside OutlineRail.
            var targetButton = outline.GetVisualDescendants().OfType<Button>().ElementAt(2);
            var buttonPoint = targetButton.TranslatePoint(new Avalonia.Point(targetButton.Bounds.Width / 2, targetButton.Bounds.Height / 2), window)!.Value;
            window.MouseDown(buttonPoint, Avalonia.Input.MouseButton.Left);
            window.MouseUp(buttonPoint, Avalonia.Input.MouseButton.Left);
            Ui.Flush();

            // Moving pointer away closes the rail unconditionally, even if the clicked button kept focus.
            window.MouseMove(new Avalonia.Point(20, 20));
            Ui.Flush();
            Assert.DoesNotContain("expanded", outline.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    // Brushes.Transparent is see-through white, so a brush fade from it to a dark surface flashes light grey on the way.
    [AvaloniaFact]
    public async Task OutlineRail_FadesInItsBackdropWithoutAFlashOfAnotherColour()
    {
        var app = Application.Current!;
        var oldVariant = app.RequestedThemeVariant;
        app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        var view = new SettingsView { DataContext = Create(Store) };
        var window = new Window { Width = 780, Height = 760, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var outline = view.FindControl<Border>("OutlineRail")!;
            Assert.True(window.TryFindResource("PageBrush", window.ActualThemeVariant, out var resource));
            var surface = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(resource).Color;
            var painted = new List<Avalonia.Media.Color>();

            outline.Classes.Set("expanded", true);
            await Ui.WaitForFramesUntil(() =>
            {
                var shown = outline.GetSelfAndVisualDescendants().OfType<Border>()
                    .Where(b => b == outline || b.Classes.Contains("outlineSurface"))
                    .Where(b => b.Background is Avalonia.Media.ISolidColorBrush { Color.A: > 0 })
                    .ToList();
                painted.AddRange(shown.Select(b => ((Avalonia.Media.ISolidColorBrush)b.Background!).Color));
                return shown.Any(b => b.Opacity >= 1 && ((Avalonia.Media.ISolidColorBrush)b.Background!).Color == surface);
            });

            Assert.All(painted, c => Assert.Equal((surface.R, surface.G, surface.B), (c.R, c.G, c.B)));
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = oldVariant;
        }
    }

    [AvaloniaFact]
    public async Task OutlineRail_AlignsRight_ScalesWithFontSize_AndCoversContentWithoutAFrame()
    {
        var store = Store;
        var vm = Create(store);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 760, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var outline = view.FindControl<Border>("OutlineRail")!;
            var sections = view.FindControl<StackPanel>("SectionsPanel")!;
            var defaultLabelWidth = Assert.IsType<double>(outline.Resources["OutlineLabelWidth"]);

            // Wide window: collapsed rail sits on the right without overlapping settings content.
            Capture(window, "outline-wide-collapsed");

            // Expanding keeps the indicator line on the right of each label and clear of the 720px settings column.
            outline.Classes.Set("expanded", true);
            await Ui.WaitForFramesUntil(() =>
                outline.GetVisualDescendants().OfType<Border>()
                    .Where(b => b.Classes.Contains("outlineLabelClip"))
                    .All(b => b.Bounds.Width >= defaultLabelWidth - 1));
            window.UpdateLayout();

            var firstButton = outline.GetVisualDescendants().OfType<Button>().First();
            var firstClip = firstButton.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("outlineLabelClip"));
            var firstLine = firstButton.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("outlineLine"));
            var clipLeft = firstClip.TranslatePoint(default, window)!.Value.X;
            var lineLeft = firstLine.TranslatePoint(default, window)!.Value.X;
            Assert.True(lineLeft > clipLeft, $"Expected vertical line ({lineLeft}) to sit to the right of label ({clipLeft}).");

            var sectionsRight = sections.TranslatePoint(new Avalonia.Point(sections.Bounds.Width, 0), window)!.Value.X;
            var outlineLeft = outline.TranslatePoint(default, window)!.Value.X;
            Assert.True(outlineLeft >= sectionsRight, $"Expected expanded rail ({outlineLeft}) to clear settings column ({sectionsRight}).");
            Capture(window, "outline-wide-expanded");

            // Narrower window where the expanded rail overlaps settings controls: a plain backdrop, no panel around it.
            window.Width = 780;
            Ui.Flush();
            window.UpdateLayout();
            var backdrop = outline.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("outlineSurface"));
            await Ui.WaitForFramesUntil(() => backdrop.Opacity >= 1);
            Assert.All(new[] { outline, backdrop }, b => Assert.Equal(default, b.BorderThickness));
            Assert.Equal(default, outline.Padding);
            Capture(window, "outline-narrow-expanded");

            // Larger UI scale grows the label width so section names stay unclipped.
            var resources = Application.Current!.Resources;
            var oldSmall = resources["SmallFontSize"];
            try
            {
                window.Width = 1040;
                resources["SmallFontSize"] = 18.0;
                Ui.Flush();
                window.UpdateLayout();
                var scaledLabelWidth = Assert.IsType<double>(outline.Resources["OutlineLabelWidth"]);
                Assert.True(scaledLabelWidth > defaultLabelWidth, $"Expected scaled width ({scaledLabelWidth}) > default ({defaultLabelWidth}).");
                await Ui.WaitForFramesUntil(() => firstClip.Bounds.Width >= scaledLabelWidth - 1);
                window.UpdateLayout();
                Capture(window, "outline-scaled-150");
            }
            finally
            {
                resources["SmallFontSize"] = oldSmall;
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OutlineRail_TracksImaginaryScrollDot_ReachesAboutAtBottom_AndStepsOnOverscroll()
    {
        var store = Store;
        var vm = Create(store);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 760, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var scroller = view.FindControl<ScrollViewer>("SettingsScroller")!;

            // At top-most position, Display is active.
            Assert.Equal(SettingsSectionId.Display, vm.ActiveOutlineSection);

            // Scrolling down jumps toward the lowest newly visible section (not stuck on Display), and back to top returns to Display.
            scroller.Offset = new Avalonia.Vector(0, 420);
            Ui.Flush();
            Assert.NotEqual(SettingsSectionId.Display, vm.ActiveOutlineSection);

            scroller.Offset = new Avalonia.Vector(0, 0);
            Ui.Flush();
            Assert.Equal(SettingsSectionId.Display, vm.ActiveOutlineSection);

            // Scrolling all the way to bottom reaches About.
            var maxScroll = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            scroller.Offset = new Avalonia.Vector(0, maxScroll);
            await Ui.WaitForFramesUntil(() => vm.ActiveOutlineSection == SettingsSectionId.About);
            Assert.Equal(SettingsSectionId.About, vm.ActiveOutlineSection);
            Capture(window, "settings-about");

            // Tall enough that Performance and all after it fit at once.
            window.Height = 2800;
            Ui.Flush();
            window.UpdateLayout();

            // Clicking a bottom section keeps it active at the scroll limit. A wheel tick advances one visible section.
            var perfItem = vm.VisibleOutlineItems.First(i => i.Id == SettingsSectionId.Performance);
            vm.JumpToSectionCommand.Execute(perfItem);
            Ui.Flush();
            Assert.Equal(SettingsSectionId.Performance, vm.ActiveOutlineSection);

            scroller.RaiseEvent(new Avalonia.Input.PointerWheelEventArgs(
                scroller,
                new Avalonia.Input.Pointer(1, Avalonia.Input.PointerType.Mouse, true),
                window,
                new Avalonia.Point(200, 200),
                0,
                new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PointerUpdateKind.Other),
                Avalonia.Input.KeyModifiers.None,
                new Avalonia.Vector(0, -1)));
            Ui.Flush();
            Assert.Equal(SettingsSectionId.Keys, vm.ActiveOutlineSection);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsView_UsesUniformBodyFontSize_AndInlinesRatingSourceAndIconSwitches()
    {
        var store = Store;
        store.Save(new AppSettings
        {
            OmdbKey = "omdb-key",
            TmdbKey = "tmdb-key",
            LowSpec = new LowSpecSettings { On = true },
            Ratings = new RatingVisibility { Imdb = true, Tmdb = true },
        });
        var vm = Create(store);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1040, Height = 820, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();

            var bodySize = (double)Application.Current!.Resources["BodyFontSize"]!;
            var sections = view.FindControl<StackPanel>("SectionsPanel")!;

            foreach (var toggle in sections.GetVisualDescendants().OfType<ToggleSwitch>())
                Assert.Equal(bodySize, toggle.FontSize, 2);

            foreach (var check in sections.GetVisualDescendants().OfType<CheckBox>())
                Assert.Equal(bodySize, check.FontSize, 2);

            foreach (var combo in sections.GetVisualDescendants().OfType<ComboBox>())
                Assert.Equal(bodySize, combo.FontSize, 2);

            foreach (var label in sections.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.Classes.Contains("subLabel") || t.Classes.Contains("hint")))
            {
                Assert.Equal(bodySize, label.FontSize, 2);
            }

            // Rating source and its icon toggle sit inline on the same row and align across IMDb / TMDB.
            var imdbRating = view.FindControl<ToggleSwitch>("CardImdbRatingsSwitch")!;
            var imdbIcon = view.FindControl<ToggleSwitch>("ImdbIconSwitch")!;
            var tmdbRating = view.FindControl<ToggleSwitch>("CardTmdbRatingsSwitch")!;
            var tmdbIcon = view.FindControl<ToggleSwitch>("TmdbIconSwitch")!;
            Assert.Equal("Icon", imdbIcon.OnContent);
            Assert.Equal("Icon", tmdbIcon.OnContent);

            var imdbRatingPos = imdbRating.TranslatePoint(default, sections)!.Value;
            var imdbIconPos = imdbIcon.TranslatePoint(default, sections)!.Value;
            var tmdbRatingPos = tmdbRating.TranslatePoint(default, sections)!.Value;
            var tmdbIconPos = tmdbIcon.TranslatePoint(default, sections)!.Value;
            Assert.InRange(Math.Abs(imdbRatingPos.Y - imdbIconPos.Y), 0, 1);
            Assert.InRange(Math.Abs(tmdbRatingPos.Y - tmdbIconPos.Y), 0, 1);
            Assert.True(imdbIconPos.X > imdbRatingPos.X);
            Assert.InRange(Math.Abs(imdbIconPos.X - tmdbIconPos.X), 0, 1);

            if (Environment.GetEnvironmentVariable("REELCABIN_TRACK_PREVIEW") is not null)
            {
                vm.JumpToSectionCommand.Execute(vm.VisibleOutlineItems.Single(i => i.Id == SettingsSectionId.TitleCards));
                Ui.Flush();
                Capture(window, "settings-title-cards-dual");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReturningWithinRetentionWindow_KeepsSettingsMenuState()
    {
        var clock = new ManualClock();
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "saved-key" });
        var vm = Create(store, clock);

        vm.ScrollOffset = 420;
        vm.FilterQuery = "card";
        vm.PreviewAsShow = true;
        vm.ShowsOtherPlayersDetails = true;
        vm.ShowsKeys = true;
        vm.ShowKey = true;
        vm.SetActiveOutlineSection(SettingsSectionId.TitleCards);

        vm.Closed();
        clock.Advance(SettingsViewModel.StateRetention - TimeSpan.FromSeconds(1));
        vm.Opened();
        await LoadAsync(vm);

        Assert.Equal(420, vm.ScrollOffset);
        Assert.Equal("card", vm.FilterQuery);
        Assert.True(vm.PreviewAsShow);
        Assert.True(vm.ShowsOtherPlayersDetails);
        Assert.True(vm.ShowsKeys);
        Assert.True(vm.ShowKey);
        Assert.Equal(SettingsSectionId.TitleCards, vm.ActiveOutlineSection);
    }

    [AvaloniaFact]
    public async Task ReturningAfterRetentionWindow_ResetsSettingsMenuState()
    {
        var clock = new ManualClock();
        var store = Store;
        store.Save(new AppSettings { TmdbKey = "saved-key" });
        var vm = Create(store, clock);

        vm.ScrollOffset = 420;
        vm.FilterQuery = "card";
        vm.PreviewAsShow = true;
        vm.ShowsOtherPlayersDetails = true;
        vm.ShowsKeys = true;
        vm.ShowKey = true;
        vm.SetActiveOutlineSection(SettingsSectionId.TitleCards);

        vm.Closed();
        clock.Advance(SettingsViewModel.StateRetention);
        vm.Opened();
        await LoadAsync(vm);

        Assert.Equal(0, vm.ScrollOffset);
        Assert.Equal("", vm.FilterQuery);
        Assert.False(vm.PreviewAsShow);
        Assert.False(vm.ShowsOtherPlayersDetails);
        Assert.False(vm.ShowsKeys);
        Assert.False(vm.ShowKey);
        Assert.Equal(SettingsSectionId.Display, vm.ActiveOutlineSection);
    }

    [AvaloniaFact]
    public async Task SettingsView_RestoresScrollAndSectionWithinRetention_AndResetsAfterExpiry()
    {
        var clock = new ManualClock();
        var vm = Create(timeProvider: clock);
        var window = new Window { Width = 1040, Height = 640 };
        window.Show();
        try
        {
            var firstView = new SettingsView { DataContext = vm };
            window.Content = firstView;
            Ui.Flush();
            window.UpdateLayout();

            vm.JumpToSectionCommand.Execute(vm.VisibleOutlineItems.Single(i => i.Id == SettingsSectionId.TitleCards));
            Ui.Flush();
            var savedOffset = firstView.FindControl<ScrollViewer>("SettingsScroller")!.Offset.Y;
            Assert.True(savedOffset > 100);
            Assert.Equal(SettingsSectionId.TitleCards, vm.ActiveOutlineSection);

            // Switch away to another tab and come back quickly: restores position and section.
            window.Content = new Border();
            vm.Closed();
            Ui.Flush();

            clock.Advance(TimeSpan.FromMinutes(1));
            vm.Opened();
            var secondView = new SettingsView { DataContext = vm };
            window.Content = secondView;
            Ui.Flush();
            window.UpdateLayout();
            Ui.Flush();

            var restoredOffset = secondView.FindControl<ScrollViewer>("SettingsScroller")!.Offset.Y;
            Assert.Equal(savedOffset, restoredOffset, 1.0);
            Assert.Equal(SettingsSectionId.TitleCards, vm.ActiveOutlineSection);

            // Switch away again and stay away past retention: resets back to the top.
            window.Content = new Border();
            vm.Closed();
            Ui.Flush();

            clock.Advance(SettingsViewModel.StateRetention);
            vm.Opened();
            var thirdView = new SettingsView { DataContext = vm };
            window.Content = thirdView;
            Ui.Flush();
            window.UpdateLayout();
            Ui.Flush();

            Assert.Equal(0, thirdView.FindControl<ScrollViewer>("SettingsScroller")!.Offset.Y, 1.0);
            Assert.Equal(SettingsSectionId.Display, vm.ActiveOutlineSection);
            await LoadAsync(vm);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SettingsView_RevealTakesPrecedenceOverSavedScrollOffset()
    {
        var clock = new ManualClock();
        var vm = Create(timeProvider: clock);
        var window = new Window { Width = 1040, Height = 640 };
        window.Show();
        try
        {
            var firstView = new SettingsView { DataContext = vm };
            window.Content = firstView;
            Ui.Flush();
            window.UpdateLayout();

            vm.JumpToSectionCommand.Execute(vm.VisibleOutlineItems.Single(i => i.Id == SettingsSectionId.TitleCards));
            Ui.Flush();
            var titleCardsOffset = firstView.FindControl<ScrollViewer>("SettingsScroller")!.Offset.Y;
            Assert.True(titleCardsOffset > 100);

            window.Content = new Border();
            vm.Closed();
            Ui.Flush();

            clock.Advance(TimeSpan.FromSeconds(30));
            vm.Opened();
            vm.Reveal(SettingsPart.TmdbKey);
            var secondView = new SettingsView { DataContext = vm };
            window.Content = secondView;
            Ui.Flush();
            window.UpdateLayout();
            Ui.Flush();

            var revealedOffset = secondView.FindControl<ScrollViewer>("SettingsScroller")!.Offset.Y;
            Assert.True(revealedOffset > titleCardsOffset, $"Expected reveal offset ({revealedOffset}) to scroll past TitleCards ({titleCardsOffset}).");
            await LoadAsync(vm);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsView_OpeningStartsCheckedSwitchesAtRest_AndAnimatesLaterToggles()
    {
        var store = Store;
        store.Save(new AppSettings
        {
            OmdbKey = "omdb-key",
            TmdbKey = "tmdb-key",
            Ratings = new RatingVisibility { Imdb = true, Tmdb = true, ImdbIcon = true, TmdbIcon = true, ColoredIcons = true, ShowVoteCounts = true },
        });
        var vm = Create(store);
        var window = new Window { Width = 1040, Height = 820 };
        window.Show();
        try
        {
            var view = new SettingsView { DataContext = vm };
            window.Content = view;
            window.UpdateLayout();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            var checkedVisible = view.GetVisualDescendants()
                .OfType<ToggleSwitch>()
                .Where(t => t.IsEffectivelyVisible && t.IsChecked == true)
                .ToList();
            Assert.NotEmpty(checkedVisible);

            foreach (var toggle in checkedVisible)
            {
                var track = toggle.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "PART_SwitchKnob");
                var knob = toggle.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "PART_MovingKnobs");
                Assert.True(track.Bounds.Width > 0, $"{toggle.Name} should be laid out.");
                Assert.Equal(track.Bounds.Width, Canvas.GetLeft(knob), 2);
            }

            // Once loaded, user toggles still keep their sliding knob transition.
            Ui.Flush();
            foreach (var toggle in checkedVisible)
            {
                var knob = toggle.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "PART_MovingKnobs");
                Assert.Contains(knob.Transitions!, t => t is Avalonia.Animation.DoubleTransition dt && Equals(dt.Property, Canvas.LeftProperty));
            }

            // A checked switch that starts hidden (never laid out while Settings opened) and becomes visible later
            // should also appear at rest rather than sliding in from the off side.
            vm.CardImdbOn = false;
            Ui.Flush();
            var freshView = new SettingsView { DataContext = vm };
            window.Content = freshView;
            window.UpdateLayout();
            Ui.Flush();
            var imdbIcon = freshView.FindControl<ToggleSwitch>("ImdbIconSwitch")!;
            Assert.False(imdbIcon.IsEffectivelyVisible);
            Assert.True(imdbIcon.IsChecked);

            vm.CardImdbOn = true;
            window.UpdateLayout();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var iconTrack = imdbIcon.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "PART_SwitchKnob");
            var iconKnob = imdbIcon.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "PART_MovingKnobs");
            Assert.True(iconTrack.Bounds.Width > 0);
            Assert.Equal(iconTrack.Bounds.Width, Canvas.GetLeft(iconKnob), 2);
        }
        finally
        {
            window.Close();
        }
    }
}
