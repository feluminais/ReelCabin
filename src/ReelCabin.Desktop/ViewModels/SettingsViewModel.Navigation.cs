using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

public enum SettingsSectionId
{
    Display,
    Playback,
    TitleCards,
    TitlePage,
    Ratings,
    AntiSpoiler,
    Saved,
    Archive,
    Performance,
    Account,
    Keys,
    EditedRatings,
    Shortcuts,
    About,
}

public sealed partial class SettingsOutlineItem : ObservableObject
{
    public SettingsOutlineItem(SettingsSectionId id, string title)
    {
        Id = id;
        Title = title;
    }

    public SettingsSectionId Id { get; }

    public string Title { get; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;
}

public sealed partial class SettingsViewModel
{
    private static readonly AppSettings Defaults = new();

    /// <summary>How long Settings keeps its scroll position, filter, and open panels after switching to another page.</summary>
    public static readonly TimeSpan StateRetention = TimeSpan.FromMinutes(5);

    private bool _refreshingNavigation;
    private SettingsSectionId _activeSection = SettingsSectionId.Display;
    private DateTimeOffset? _closedAt;

    private bool IsViewStateExpired() =>
        _closedAt is { } closedAt && _time.GetUtcNow() - closedAt >= StateRetention;

    /// <summary>Resets transient view state if Settings has been closed for at least <see cref="StateRetention"/>.</summary>
    internal void ExpireViewStateIfDue()
    {
        if (IsViewStateExpired()) ResetViewState();
        _closedAt = null;
    }

    private void ResetViewState()
    {
        ScrollOffset = 0;
        FilterQuery = "";
        PreviewAsShow = false;
        ShowsOtherPlayersDetails = false;
        ShowsEditedRatings = false;
        ShowsShortcuts = false;
        ShowsKeys = !_findsTitles;
        ShowKey = false;
        RevealOmdbKey = false;
        var first = VisibleOutlineItems.FirstOrDefault()?.Id ?? SettingsSectionId.Display;
        SetActiveOutlineSection(first);
    }

    private readonly record struct SectionSpec(
        SettingsSectionId Id,
        string Title,
        string Keywords,
        Func<bool> BaseVisible,
        Func<bool> IsModified);

    private IReadOnlyList<SectionSpec>? _sectionSpecs;

    public IReadOnlyList<SettingsOutlineItem> OutlineItems { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SettingsOutlineItem> VisibleOutlineItems { get; private set; } = [];

    /// <summary>Raised when visible sections change, so the view updates hairlines and scroll spy.</summary>
    public event Action? SectionsChanged;

    /// <summary>Raised when the user picks a section from the hover jump menu.</summary>
    public event Action<SettingsSectionId>? JumpRequested;

    // ---- Title cards live preview (Movie / Show switch) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewMovie), nameof(IsPreviewShow), nameof(PreviewCardTitle), nameof(PreviewCardSubtitle), nameof(PreviewCardRatings), nameof(HasPreviewRatings), nameof(PreviewsMyRating))]
    public partial bool PreviewAsShow { get; set; }

    public bool IsPreviewMovie => !PreviewAsShow;

    public bool IsPreviewShow => PreviewAsShow;

    [RelayCommand]
    private void PickPreviewKind(bool asShow) => PreviewAsShow = asShow;

    public string PreviewCardTitle => PreviewAsShow
        ? "The Lord of the Rings: The Rings of Power"
        : "Everything Everywhere All at Once";

    public string PreviewCardSubtitle => PreviewAsShow
        ? ShowSeriesEpisodeCounts ? "2022–2024 · 2 seasons · 16 episodes" : "2022–2024 · 2 seasons"
        : "2022 · 2h 19m";

    public IReadOnlyList<RatingPick> PreviewCardRatings
    {
        get
        {
            var lead = TmdbRatingsFirst ? RatingSource.Tmdb : RatingSource.Imdb;
            var picks = RatingProjection.Of(8.5, lead, tmdb: 8.1, imdb: 8.5, tmdbVotes: 14_200, imdbVotes: 542_000);
            var visibility = new RatingVisibility
            {
                CardTmdb = !ShowsOwnerParts || (_savedKeys.Tmdb && _imdbRatings ? CardTmdbOn : true),
                CardImdb = !ShowsOwnerParts || (_savedKeys.Tmdb && _imdbRatings ? CardImdbOn : true),
                TmdbIcon = TmdbIconOn,
                ImdbIcon = ImdbIconOn,
                ColoredIcons = ColoredIconsOn,
                ShowVoteCounts = ShowVoteCounts,
                Movies = MovieRatings,
                Shows = ShowsRatings,
            };
            return visibility.Shown(picks, PreviewAsShow ? RatingPlace.Shows : RatingPlace.Movies);
        }
    }

    public bool HasPreviewRatings => PreviewCardRatings.Count > 0;

    public bool PreviewsMyRating => CanRate && CardMyRating && (PreviewAsShow ? ShowsRatings : MovieRatings);

    // ---- Setup disclosures ----

    /// <summary>Sources disclosure: open until a key is saved, folded once configured.</summary>
    [ObservableProperty]
    public partial bool ShowsKeys { get; set; }

    [RelayCommand]
    private void ToggleKeys() => ShowsKeys = !ShowsKeys;

    /// <summary>Other players (external playback tracking) disclosure: folded by default, auto-opens when searched.</summary>
    [ObservableProperty]
    public partial bool ShowsOtherPlayersDetails { get; set; }

    [RelayCommand]
    private void ToggleOtherPlayers() => ShowsOtherPlayersDetails = !ShowsOtherPlayersDetails;

    public string OtherPlayersSummary => FollowOtherPlayers ? "On" : "Off";

    // ---- Filter and scopes ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilterQuery))]
    public partial string FilterQuery { get; set; } = "";

    public bool HasFilterQuery => !string.IsNullOrWhiteSpace(FilterQuery);

    partial void OnFilterQueryChanged(string value) => RefreshNavigation();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResetToDefaults))]
    public partial int ModifiedCount { get; private set; }

    public bool CanResetToDefaults => ModifiedCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoMatches))]
    public partial bool HasVisibleSections { get; private set; } = true;

    public bool ShowNoMatches => !HasVisibleSections;

    [ObservableProperty]
    public partial bool ShowDisplaySection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowPlaybackSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowKeysSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowEditedRatingsSection { get; private set; }

    [ObservableProperty]
    public partial bool ShowTitleCardsSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowTitlePageSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowRatingsSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowAntiSpoilerSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowSavedSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowArchiveSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowPerformanceSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowAccountSection { get; private set; }

    [ObservableProperty]
    public partial bool ShowShortcutsSection { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowAboutSection { get; private set; } = true;

    [RelayCommand]
    private void ClearFilter() => FilterQuery = "";

    [RelayCommand]
    private void JumpToSection(SettingsOutlineItem? item)
    {
        if (item is null) return;
        SetActiveOutlineSection(item.Id);
        JumpRequested?.Invoke(item.Id);
    }

    public void SetActiveOutlineSection(SettingsSectionId id)
    {
        _activeSection = id;
        foreach (var item in OutlineItems)
            item.IsActive = item.Id == id;
    }

    public SettingsSectionId ActiveOutlineSection => _activeSection;

    private void InitNavigation()
    {
        // Open Sources automatically when nothing is configured yet. Fold once set up.
        ShowsKeys = !_findsTitles;

        _sectionSpecs =
        [
            new(SettingsSectionId.Display, "Display",
                "display appearance theme dark light default star platinum purple haze hierophant green ui size font scale grow wide window questions dont don't ask again",
                () => true,
                IsDisplayModified),
            new(SettingsSectionId.Playback, "Playback",
                "playback player default video mpv vlc mpc potplayer kodi media player movies tv browse other program audio language subtitles track preferences detect when closing end credits start built-in ends at time skip length seconds back forward quality original 1080p 720p 480p other players follow external ipc port password",
                () => true,
                IsPlaybackModified),
            new(SettingsSectionId.TitleCards, "Title cards",
                "title cards poster tile size scroll long text auto marquee episode counts series movie show preview ratings on cards imdb tmdb ratings imdb icon tmdb icon vote counts my rating show ratings in continue watching recently added movies shows collection tiles folder colour color",
                () => true,
                IsTitleCardsModified),
            new(SettingsSectionId.TitlePage, "Title page",
                "title page fields movies shows " + string.Join(' ', Enum.GetValues<TitleKind>()
                    .SelectMany(kind => FieldCatalog.All.Select(f => FieldLabels.Of(f.Field, kind))).Distinct()),
                () => true,
                () => TitlePage.IsModified),
            new(SettingsSectionId.Ratings, "Ratings",
                "ratings rating sources imdb tmdb title page search episode graph order show tmdb first imdb icon tmdb icon colour color icons colored vote counts my ratings rate episodes",
                () => true,
                IsRatingsModified),
            new(SettingsSectionId.AntiSpoiler, "Anti-spoiler",
                "anti-spoiler spoiler cast episode count actor episode frames pictures stills",
                () => true,
                () => ShowCastEpisodeCount != Defaults.ShowCastEpisodeCount || ShowEpisodeFrames != Defaults.ShowEpisodeFrames),
            new(SettingsSectionId.Saved, "Saved",
                "saved watchlist list later remove leave movies shows never downloaded started watched",
                () => HasSavedList,
                () => SelectedMovieRemoval?.Value != Defaults.Saved.Movies || SelectedShowRemoval?.Value != Defaults.Saved.Shows),
            new(SettingsSectionId.Archive, "Archive",
                "archive move titles when files are deleted removed gone missing watch history keep forget",
                () => ShowsOwnerParts,
                () => ArchiveDeleted != Defaults.ArchiveDeleted),
            new(SettingsSectionId.Performance, "Performance",
                "performance low-spec low spec slow pc still motion animations smooth scrolling light posters memory don't sleep keep awake streams downloads sharing playing open tray",
                () => true,
                () => LowSpecOn != Defaults.LowSpec.On || ChosenAwake != Defaults.KeepAwake),
            new(SettingsSectionId.Account, "Account",
                "account server signed in name password sign out use this pc library",
                () => ShowAccount,
                () => false),
            new(SettingsSectionId.Keys, "Sources",
                "sources api keys omdb key tmdb key imdb pack ratings file download database wikidata wikipedia no key",
                () => ShowOmdbKey || ShowTmdbKey || ShowImdbData,
                () => false),
            new(SettingsSectionId.EditedRatings, "Edited ratings",
                "edited ratings manual score reset provider",
                () => HasEditedRatings,
                () => false),
            new(SettingsSectionId.Shortcuts, "Shortcuts",
                "shortcuts keyboard keys hotkeys ctrl alt shift esc enter backspace",
                () => true,
                () => false),
            new(SettingsSectionId.About, "About",
                "about version update github check new versions tmdb attribution imdb credit",
                () => true,
                () => CheckForUpdates != Defaults.CheckForUpdates),
        ];

        OutlineItems = _sectionSpecs.Select(s => new SettingsOutlineItem(s.Id, s.Title)).ToList();
        PropertyChanged += OnNavigationInputChanged;
        TrackPreferences.PropertyChanged += (_, _) => RefreshNavigation();
        RefreshNavigation();
    }

    private void OnNavigationInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshingNavigation) return;
        // Typed text that no section is shown or counted as changed by.
        if (e.PropertyName is nameof(TmdbKey) or nameof(KeyStatus) or nameof(OmdbKey) or nameof(OmdbKeyStatus)) return;
        if (e.PropertyName is nameof(FilterQuery) or nameof(ModifiedCount) or nameof(CanResetToDefaults)
            or nameof(HasVisibleSections) or nameof(ShowNoMatches) or nameof(HasFilterQuery)
            or nameof(ShowDisplaySection) or nameof(ShowPlaybackSection) or nameof(ShowTitleCardsSection) or nameof(ShowTitlePageSection) or nameof(ShowRatingsSection) or nameof(ShowAntiSpoilerSection)
            or nameof(ShowSavedSection) or nameof(ShowArchiveSection) or nameof(ShowAccountSection) or nameof(ShowKeysSection) or nameof(ShowEditedRatingsSection)
            or nameof(ShowPerformanceSection) or nameof(ShowShortcutsSection) or nameof(ShowAboutSection)
            or nameof(ShowsEditedRatings) or nameof(ShowsShortcuts) or nameof(ShowsKeys) or nameof(ShowsOtherPlayersDetails)
            or nameof(OtherPlayersSummary) or nameof(VisibleOutlineItems)
            or nameof(PreviewAsShow) or nameof(IsPreviewMovie) or nameof(IsPreviewShow)
            or nameof(PreviewCardTitle) or nameof(PreviewCardSubtitle) or nameof(PreviewCardRatings) or nameof(HasPreviewRatings) or nameof(PreviewsMyRating))
            return;

        if (e.PropertyName == nameof(FollowOtherPlayers)) OnPropertyChanged(nameof(OtherPlayersSummary));
        if (e.PropertyName is nameof(ShowSeriesEpisodeCounts))
            OnPropertyChanged(nameof(PreviewCardSubtitle));
        if (e.PropertyName is nameof(CanRate) or nameof(CardMyRating) or nameof(MovieRatings) or nameof(ShowsRatings))
            OnPropertyChanged(nameof(PreviewsMyRating));
        if (e.PropertyName is nameof(TmdbRatingsFirst) or nameof(CardTmdbOn) or nameof(CardImdbOn)
            or nameof(TmdbIconOn) or nameof(ImdbIconOn) or nameof(ColoredIconsOn) or nameof(ShowVoteCounts)
            or nameof(MovieRatings) or nameof(ShowsRatings))
        {
            OnPropertyChanged(nameof(PreviewCardRatings));
            OnPropertyChanged(nameof(HasPreviewRatings));
        }

        RefreshNavigation();
    }

    private bool IsDisplayModified() =>
        (SelectedTheme?.Id ?? Defaults.ThemeId) != Defaults.ThemeId
        || (SelectedUiSize?.Percent ?? Defaults.UiSizePercent) != Defaults.UiSizePercent
        || GrowWithWindow != Defaults.GrowWithWindow;

    private bool IsTitleCardsModified() =>
        TileSizePercent != 100
        || ScrollLongText != Defaults.ScrollLongText
        || ShowSeriesEpisodeCounts != Defaults.ShowSeriesEpisodeCounts
        || TmdbIconOn != Defaults.Ratings.TmdbIcon
        || ImdbIconOn != Defaults.Ratings.ImdbIcon
        || ShowVoteCounts != Defaults.Ratings.ShowVoteCounts
        || (CanRate && CardMyRating != Defaults.Ratings.MyRating)
        || ContinueWatchingRatings != Defaults.Ratings.ContinueWatching
        || RecentlyAddedRatings != Defaults.Ratings.RecentlyAdded
        || MovieRatings != Defaults.Ratings.Movies
        || ShowsRatings != Defaults.Ratings.Shows
        || CollectionTiles.CanReset
        || (ShowRatingSource && (CardTmdbOn, CardImdbOn) != DefaultRatingSources(_savedKeys.Tmdb, _imdbRatings));

    private bool IsRatingsModified()
    {
        if ((SelectedGrid?.Value ?? Defaults.GridRatings) != Defaults.GridRatings
            || ColoredIconsOn != Defaults.Ratings.ColoredIcons
            || PageTmdbIconOn != Defaults.Ratings.PagesShowTmdbIcon
            || PageImdbIconOn != Defaults.Ratings.PagesShowImdbIcon
            || PageVoteCounts != Defaults.Ratings.PagesShowVoteCounts
            || (CanRate && RateEpisodes != Defaults.RateEpisodes))
            return true;

        if (!ShowRatingSource)
            return false;

        return TmdbRatingsFirst != (Defaults.RatingSource == RatingSource.Tmdb)
            || (TmdbRatingsOn, ImdbRatingsOn) != DefaultRatingSources(_savedKeys.Tmdb, _imdbRatings);
    }

    private bool IsPlaybackModified()
    {
        if (TrackPreferences.Audio?.Code is not null || TrackPreferences.Subtitles?.Code is not null) return true;
        if (EndsAtCredits != Defaults.Player.EndsAtCredits
            || ChatBubbles != Defaults.ChatBubbles
            || (SelectedSkip?.Seconds ?? Defaults.Player.SkipSeconds) != Defaults.Player.SkipSeconds
            || (ShowQuality && (SelectedQuality?.Pick ?? Defaults.Player.Quality) != Defaults.Player.Quality))
            return true;
        if (ShowFindCredits && FindCredits != Defaults.FindCredits) return true;
        if (ShowOtherPlayers && (FollowOtherPlayers != Defaults.FollowOtherPlayers
            || MpcPort.Trim() != Defaults.MpcWebPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
            || VlcPort.Trim() != Defaults.VlcWebPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
            || !string.IsNullOrWhiteSpace(VlcPassword)))
            return true;

        try
        {
            var saved = _settings.Load();
            return !string.IsNullOrWhiteSpace(saved.DefaultPlayerId) || !string.IsNullOrWhiteSpace(saved.CustomPlayerPath);
        }
        catch (SettingsUnreadableException)
        {
            return false;
        }
    }

    private static readonly string[] OtherPlayersTerms = ["other", "follow", "external", "ipc", "port", "password", "vlc", "mpc"];

    private void RefreshNavigation()
    {
        if (_sectionSpecs is null || _refreshingNavigation) return;
        _refreshingNavigation = true;
        try
        {
            var terms = FilterQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var searching = terms.Length > 0;
            int modified = 0;
            bool anyVisible = false;
            SettingsSectionId? firstVisible = null;
            bool activeStillVisible = false;

            for (var i = 0; i < _sectionSpecs.Count; i++)
            {
                var spec = _sectionSpecs[i];
                var available = spec.BaseVisible();
                if (available && spec.IsModified()) modified++;

                var matchesQuery = !searching || terms.All(t =>
                    spec.Keywords.Contains(t, StringComparison.OrdinalIgnoreCase)
                    || spec.Title.Contains(t, StringComparison.OrdinalIgnoreCase));

                var shown = available && matchesQuery;
                SetSectionVisible(spec.Id, shown);
                OutlineItems[i].IsVisible = shown;

                // Searching directly into a folded setup section opens it so the matching control is immediately usable.
                if (shown && searching)
                {
                    if (spec.Id == SettingsSectionId.Keys) ShowsKeys = true;
                    if (spec.Id == SettingsSectionId.Shortcuts) ShowsShortcuts = true;
                    if (spec.Id == SettingsSectionId.Playback && ShowOtherPlayers
                        && terms.Any(t => OtherPlayersTerms.Any(k => k.Contains(t, StringComparison.OrdinalIgnoreCase))))
                        ShowsOtherPlayersDetails = true;
                }

                if (shown)
                {
                    anyVisible = true;
                    firstVisible ??= spec.Id;
                    if (spec.Id == _activeSection) activeStillVisible = true;
                }
            }

            ModifiedCount = modified;
            HasVisibleSections = anyVisible;
            // The same list keeps its buttons, and with them the focus.
            var visible = OutlineItems.Where(i => i.IsVisible).ToList();
            if (!visible.SequenceEqual(VisibleOutlineItems)) VisibleOutlineItems = visible;

            if (!activeStillVisible && firstVisible is { } first)
                SetActiveOutlineSection(first);
            else if (activeStillVisible)
                SetActiveOutlineSection(_activeSection);

            OnPropertyChanged(nameof(OtherPlayersSummary));
            OnPropertyChanged(nameof(PreviewCardRatings));
            OnPropertyChanged(nameof(HasPreviewRatings));
            OnPropertyChanged(nameof(CanResetToDefaults));
        }
        finally
        {
            _refreshingNavigation = false;
        }

        SectionsChanged?.Invoke();
    }

    private void SetSectionVisible(SettingsSectionId id, bool visible)
    {
        switch (id)
        {
            case SettingsSectionId.Display: ShowDisplaySection = visible; break;
            case SettingsSectionId.Playback: ShowPlaybackSection = visible; break;
            case SettingsSectionId.Keys: ShowKeysSection = visible; break;
            case SettingsSectionId.EditedRatings: ShowEditedRatingsSection = visible; break;
            case SettingsSectionId.TitleCards: ShowTitleCardsSection = visible; break;
            case SettingsSectionId.TitlePage: ShowTitlePageSection = visible; break;
            case SettingsSectionId.Ratings: ShowRatingsSection = visible; break;
            case SettingsSectionId.AntiSpoiler: ShowAntiSpoilerSection = visible; break;
            case SettingsSectionId.Saved: ShowSavedSection = visible; break;
            case SettingsSectionId.Archive: ShowArchiveSection = visible; break;
            case SettingsSectionId.Performance: ShowPerformanceSection = visible; break;
            case SettingsSectionId.Account: ShowAccountSection = visible; break;
            case SettingsSectionId.Shortcuts: ShowShortcutsSection = visible; break;
            case SettingsSectionId.About: ShowAboutSection = visible; break;
        }
    }
}
