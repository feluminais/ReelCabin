using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MediaControls;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Settings: the TMDB key, the player, and About with the TMDB attribution. Saving the key writes settings.json;
/// <see cref="SettingsStore.Changed"/> is what restarts identification. The key is never logged or put in a message.
/// A viewer has no key to enter and no outside players to follow, and gets an account section instead. A PC on its own
/// library gets the way to a server.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    public const string HelpUrl = "https://www.themoviedb.org/settings/api";
    public const string TmdbSignUpUrl = "https://www.themoviedb.org/signup";
    public const string OmdbHelpUrl = "https://www.omdbapi.com/apikey.aspx";
    public const string Attribution = "This product uses the TMDB API but is not endorsed or certified by TMDB.";

    private readonly SettingsStore _settings;
    private readonly PlayerDetector _detector;
    private readonly ActivityHub _hub;
    private readonly Func<Task<string?>> _browsePlayer;
    private readonly Action<string> _openUrl;
    private readonly BackgroundQuery _query;
    private readonly FollowChecks? _followChecks;

    // Told of every save of a key field, also one that left the key as it was: a rejected key is then tried again.
    private readonly Action? _keySaved;
    private readonly Action? _openKeyGuide;
    private readonly Func<string, CancellationToken, Task<KeyCheckResult>>? _verifyTmdbKey;
    private readonly Func<string, CancellationToken, Task<KeyCheckResult>>? _verifyOmdbKey;
    private readonly TimeProvider _time;
    private const string UnreadableMessage = "Settings weren't saved because they couldn't be read. Restart ReelCabin and try again.";
    private const string NotSavedMessage = "Couldn't save that change. See the status panel.";

    private readonly UndoNoticeViewModel _notice;
    private bool _applying;
    private string _savedTmdbKey;
    private string _savedOmdbKey;
    private CollectionLook _savedCollectionTiles;
    private bool _readFailed;
    private int _tmdbEdits;
    private int _omdbEdits;

    public SettingsViewModel(
        SettingsStore settings,
        PlayerDetector detector,
        ActivityHub hub,
        Func<Task<string?>> browsePlayer,
        Action<string> openUrl,
        AppCapabilities? capabilities = null,
        AccountViewModel? account = null,
        Action? openKeyGuide = null,
        EditedRatingsViewModel? editedRatings = null,
        Action? keySaved = null,
        FollowChecks? followChecks = null,
        ImdbDataViewModel? imdbData = null,
        Func<string, CancellationToken, Task<KeyCheckResult>>? verifyTmdbKey = null,
        Func<string, CancellationToken, Task<KeyCheckResult>>? verifyOmdbKey = null,
        TimeProvider? timeProvider = null,
        UndoNoticeViewModel? notice = null,
        PersonalRatings? mine = null)
        : base("Settings")
    {
        if (mine is not null)
        {
            CanRate = mine.IsOn;
            mine.Changed += () => Dispatcher.UIThread.Post(() => CanRate = mine.IsOn);
        }
        _notice = notice ?? new UndoNoticeViewModel(timeProvider);
        _time = timeProvider ?? TimeProvider.System;
        ImdbData = imdbData;
        if (imdbData is not null) imdbData.Changed += ReadSavedKeys;
        GridOptions = [.. Enum.GetValues<GridRatings>().Select(g => new GridOption(g, GridSourceOption.LabelOf(g)))];
        SavedRemovalOptions = [.. Enum.GetValues<SavedRemoval>().Select(r => new SavedRemovalOption(r, SavedRemovalOption.LabelOf(r)))];
        _keySaved = keySaved;
        _followChecks = followChecks;
        _openKeyGuide = openKeyGuide;
        _verifyTmdbKey = verifyTmdbKey;
        _verifyOmdbKey = verifyOmdbKey;
        _settings = settings;
        _detector = detector;
        _hub = hub;
        _browsePlayer = browsePlayer;
        _openUrl = openUrl;
        ShowsOwnerParts = (capabilities ?? AppCapabilities.Local).Connection is null;
        Account = account;
        EditedRatings = editedRatings;
        _query = new BackgroundQuery(hub, "the players");
        FollowWindowsMode();
        var saved = settings.Load();
        TrackPreferences = new TrackPreferencesViewModel(saved.PlaybackTracks ?? new(), SaveTrackPreference);
        _savedCollectionTiles = saved.CollectionTiles ?? new();
        CollectionTiles = new CollectionLookEditor(_savedCollectionTiles);
        CollectionTiles.Settled += SaveCollectionTiles;
        (_savedTmdbKey, _savedOmdbKey) = (saved.TmdbKey ?? "", saved.OmdbKey ?? "");
        (TmdbKey, OmdbKey) = (_savedTmdbKey, _savedOmdbKey);
        _savedKeys = (saved.HasTmdbKey, saved.HasOmdbKey);
        _findsTitles = saved.CanFindTitles;
        _imdbRatings = saved.HasImdbRatings;
        ShowSources(saved);
        TitlePage = new TitlePageFieldsViewModel(SaveTitlePage, ShowsOwnerParts);
        TitlePage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TitlePageFieldsViewModel.IsModified)) RefreshNavigation();
        };
        ShowChoices(saved);

        InitNavigation();
        SkipsQuestions = saved.SkipsQuestions;
        settings.Changed += changed =>
        {
            if (Dispatcher.UIThread.CheckAccess()) SkipsQuestions = changed.SkipsQuestions;
            else Dispatcher.UIThread.Post(() => SkipsQuestions = settings.Load().SkipsQuestions);
        };
    }

    private bool ShowsOwnerParts { get; }

    public EditedRatingsViewModel? EditedRatings { get; }

    public bool HasEditedRatings => EditedRatings is not null;

    /// <summary>The Edited ratings part is open and shows its list.</summary>
    [ObservableProperty]
    public partial bool ShowsEditedRatings { get; set; }

    [RelayCommand]
    private void ToggleEditedRatings() => ShowsEditedRatings = !ShowsEditedRatings && HasEditedRatings;

    partial void OnShowsEditedRatingsChanged(bool value)
    {
        if (value && EditedRatings is { } ratings) _ = ratings.LoadAsync();
    }

    /// <summary>The Shortcuts list is open. It starts folded.</summary>
    [ObservableProperty]
    public partial bool ShowsShortcuts { get; set; }

    [RelayCommand]
    private void ToggleShortcuts() => ShowsShortcuts = !ShowsShortcuts;

    // ---- Account ----

    /// <summary>A viewer's account section. Null on a PC that shows its own library.</summary>
    public AccountViewModel? Account { get; }

    public bool ShowAccount => Account is not null;

    // ---- Sources ----

    /// <summary>What a TMDB key adds to the sources that are on, or would.</summary>
    [ObservableProperty]
    public partial string TmdbAdds { get; private set; } = "";

    /// <summary>As <see cref="TmdbAdds"/>, for an OMDb key.</summary>
    [ObservableProperty]
    public partial string OmdbAdds { get; private set; } = "";

    /// <summary>As <see cref="TmdbAdds"/>, for Wikidata with Wikipedia.</summary>
    [ObservableProperty]
    public partial string WikidataAdds { get; private set; } = "";

    /// <summary>Titles are looked up at Wikidata and Wikipedia. Nothing is sent there while this is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWikidata))]
    public partial bool Wikidata { get; set; }

    partial void OnWikidataChanged(bool value) => SaveChoice(s => s with { Wikidata = value }, v => Wikidata = v, value, !value, ReadSavedKeys);

    /// <summary>Off, it is only offered while it has something the other sources don't.</summary>
    public bool ShowWikidata => ShowsOwnerParts && (Wikidata || _wikidataHasMore);

    private bool _wikidataHasMore;

    /// <summary>The key guide's third way in: only while no key is saved.</summary>
    public bool OffersNoKey => _savedKeys is (false, false);

    [RelayCommand]
    private void StartWithoutKey() => Wikidata = true;

    private void ShowSources(AppSettings saved)
    {
        (TmdbAdds, OmdbAdds) = (SourceAdds.Line(TitleSource.Tmdb, saved) ?? "", SourceAdds.Line(TitleSource.Omdb, saved) ?? "");
        var more = SourceAdds.Line(TitleSource.Wikidata, saved);
        _wikidataHasMore = more is not null;
        WikidataAdds = more ?? "Fills gaps in titles from the other sources";
        Show(v => Wikidata = v, saved.Wikidata);
        OnPropertyChanged(nameof(ShowWikidata));
        OnPropertyChanged(nameof(OffersNoKey));
    }

    // ---- TMDB key ----

    /// <summary>TMDB answers a viewer through the owner's key.</summary>
    public bool ShowTmdbKey => ShowsOwnerParts;

    [ObservableProperty]
    public partial string TmdbKey { get; set; } = "";

    /// <summary>The key is shown as dots until this is on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyMask), nameof(ShowKeyText))]
    public partial bool ShowKey { get; set; }

    public string ShowKeyText => ShowKey ? "Hide" : "Show";

    /// <summary>
    /// The key box's PasswordChar. TextBox.RevealPassword is not used: the TextBox turns it off whenever it loses
    /// focus, and a masked box refuses Copy.
    /// </summary>
    public char KeyMask => ShowKey ? default : '•';

    private const string NotSavedYet = "Not saved";

    /// <summary>"Saved", "Key removed" or why saving failed. While the box differs from the saved key, "Not saved".</summary>
    [ObservableProperty]
    public partial string KeyStatus { get; private set; } = "";

    public string HelpLinkText => "Get a free key";

    partial void OnTmdbKeyChanged(string value)
    {
        _tmdbEdits++;
        KeyStatus = TmdbAuth.NormalizeKey(value) == _savedTmdbKey ? "" : NotSavedYet;
    }

    [RelayCommand]
    private async Task SaveKeyAsync()
    {
        var key = TmdbAuth.NormalizeKey(TmdbKey);
        if (key.Length > 0 && !TmdbAuth.IsValidFormat(key))
        {
            KeyStatus = "Paste the TMDB API key or read access token on its own.";
            return;
        }

        var saved = Update(s => s with { TmdbKey = key.Length == 0 ? null : key });

        TmdbKey = key;
        KeyStatus = KeyStatusAfter(key, saved);
        ReadSavedKeys();
        if (saved) _keySaved?.Invoke();
        if (saved && key.Length > 0 && _verifyTmdbKey is { } verify)
            await VerifyTmdbKeyAsync(verify, key);
    }

    private async Task VerifyTmdbKeyAsync(Func<string, CancellationToken, Task<KeyCheckResult>> verify, string key)
    {
        var edits = _tmdbEdits;
        KeyStatus = "Checking key…";
        KeyCheckResult check;
        try
        {
            check = await verify(key, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Verifying the TMDB key failed: {e.GetType().Name}");
            check = new KeyCheckResult(KeyCheckStatus.Error);
        }

        if (edits != _tmdbEdits) return;

        KeyStatus = check.Status switch
        {
            KeyCheckStatus.Valid => "Saved and verified",
            KeyCheckStatus.Rejected => "Saved, but TMDB rejected this key.",
            KeyCheckStatus.Suspended => "Saved, but TMDB suspended this key.",
            KeyCheckStatus.Offline => "Saved (couldn't reach TMDB to check it).",
            KeyCheckStatus.InvalidFormat => "Paste the TMDB API key or read access token on its own.",
            _ => check.Message is { } msg ? $"Saved ({msg})" : "Saved",
        };
    }

    [RelayCommand]
    private void OpenHelpLink() => OpenInBrowser(HelpUrl);

    [RelayCommand]
    private void OpenTmdbSignUp() => OpenInBrowser(TmdbSignUpUrl);

    // ---- Key guide ----

    public bool CanOpenKeyGuide => ShowsOwnerParts && _openKeyGuide is not null;

    /// <summary>The guide's closing button: skipping while nothing finds titles, done once something does.</summary>
    public string KeyGuideCloseText => _findsTitles ? "Done" : "Skip for now";

    [RelayCommand]
    private void OpenKeyGuide() => _openKeyGuide?.Invoke();

    private string KeyStatusAfter(string key, bool saved) => _readFailed ? UnreadableMessage
        : !saved ? "Couldn't save the key. See the status panel."
        : key.Length == 0 ? "Key removed"
        : "Saved";

    private void OpenInBrowser(string url)
    {
        try
        {
            _openUrl(url);
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Warning, $"Couldn't open the browser: {e.Message}", $"Open {url} yourself.");
        }
    }

    // ---- Ratings ----

    // Whether a TMDB and an OMDb key are saved. What was typed and not saved yet doesn't count.
    private (bool Tmdb, bool Omdb) _savedKeys;

    // A key is saved, or Wikidata is on.
    private bool _findsTitles;

    // IMDb ratings are at hand: by OMDb key, from IMDb's file, or both.
    private bool _imdbRatings;

    /// <summary>The IMDb ratings file. Null on a viewer's PC, whose ratings come from the owner's.</summary>
    public ImdbDataViewModel? ImdbData { get; }

    public bool ShowImdbData => ImdbData is not null && ShowsOwnerParts;

    /// <summary>
    /// The sources are a choice only with both at hand (a TMDB key, and IMDb ratings by key or file), which one shows
    /// first included. With one, that source's rating is shown. A viewer sees the owner's choice.
    /// </summary>
    public bool ShowRatingSource => ShowsOwnerParts && _savedKeys.Tmdb && _imdbRatings;

    /// <summary>TMDB's rating is shown first, where a title has one, instead of IMDb's.</summary>
    [ObservableProperty]
    public partial bool TmdbRatingsFirst { get; set; }

    partial void OnTmdbRatingsFirstChanged(bool value) =>
        SaveChoice(s => s with { RatingSource = value ? RatingSource.Tmdb : RatingSource.Imdb }, v => TmdbRatingsFirst = v, value, !value);

    /// <summary>Which of the two IMDb sources answers first, while both are set up. Null otherwise.</summary>
    public string? SourceOrder => _savedKeys.Omdb && ImdbData?.IsLoaded == true
        ? "IMDb ratings come from the IMDb pack. OMDb fills in seasons the pack doesn't have."
        : null;

    public bool HasSourceOrder => SourceOrder is not null;

    public IReadOnlyList<GridOption> GridOptions { get; }

    /// <summary>Whose ratings colour the episode graph. Its picker changes this too.</summary>
    [ObservableProperty]
    public partial GridOption? SelectedGrid { get; set; }

    partial void OnSelectedGridChanged(GridOption? oldValue, GridOption? newValue)
    {
        if (newValue is null || oldValue is null || newValue == oldValue) return;

        SaveChoice(s => s with { GridRatings = newValue.Value }, v => SelectedGrid = v, newValue, oldValue);
    }

    private void ShowWhatOthersSaved()
    {
        try
        {
            var saved = _settings.Load();
            if (SelectedGrid?.Value != saved.GridRatings) Show(v => SelectedGrid = v, GridOptions.First(o => o.Value == saved.GridRatings));
            Show(ShowPlayerChoices, saved.Player.Kept());
        }
        catch (SettingsUnreadableException)
        {
            // What is shown stays. Saving says why it can't.
        }
    }

    /// <summary>The part of the page another page sent the viewer to, until the view has shown it.</summary>
    public SettingsPart? PendingReveal { get; private set; }

    /// <summary>Raised when <see cref="PendingReveal"/> is set.</summary>
    public event Action? RevealRequested;

    /// <summary>Scrolls the page to <paramref name="part"/> once it is on screen.</summary>
    public void Reveal(SettingsPart part)
    {
        if (HasFilterQuery) ClearFilter();
        ShowsKeys = true;
        PendingReveal = part;
        RevealRequested?.Invoke();
    }

    /// <summary>The view has shown it.</summary>
    public SettingsPart? TakeReveal()
    {
        var part = PendingReveal;
        PendingReveal = null;
        return part;
    }

    // ---- Which ratings are shown ----
    // The Ratings section holds the switches for title pages, search and the episode graph, and Title cards holds those
    // for cards. Which source comes first and the icons' colours apply to both.

    /// <summary>The order matters only while both sources are shown somewhere.</summary>
    public bool ShowRatingOrder => ShowRatingSource && ((TmdbRatingsOn && ImdbRatingsOn) || (CardTmdbOn && CardImdbOn));

    public string RatingPlacesTitle => "Show ratings in";

    /// <summary>A card icon is a choice while its source's ratings can show on cards: with one key, that key's source.</summary>
    public bool ShowTmdbIconSwitch => !ShowsOwnerParts || ((_savedKeys.Tmdb, _imdbRatings) is (true, true) ? CardTmdbOn : (_savedKeys.Tmdb, _imdbRatings) is not (false, true));

    public bool ShowImdbIconSwitch => !ShowsOwnerParts || ((_savedKeys.Tmdb, _imdbRatings) is (true, true) ? CardImdbOn : (_savedKeys.Tmdb, _imdbRatings) is not (true, false));

    /// <summary>The same as <see cref="ShowTmdbIconSwitch"/>, for title pages, search and the episode graph.</summary>
    public bool ShowPageTmdbIconSwitch => !ShowsOwnerParts || ((_savedKeys.Tmdb, _imdbRatings) is (true, true) ? TmdbRatingsOn : (_savedKeys.Tmdb, _imdbRatings) is not (false, true));

    public bool ShowPageImdbIconSwitch => !ShowsOwnerParts || ((_savedKeys.Tmdb, _imdbRatings) is (true, true) ? ImdbRatingsOn : (_savedKeys.Tmdb, _imdbRatings) is not (true, false));

    public bool ShowPageImdbRatingRow => ShowRatingSource || ShowPageImdbIconSwitch;

    public bool ShowPageTmdbRatingRow => ShowRatingSource || ShowPageTmdbIconSwitch;

    public bool ShowImdbRatingRow => ShowRatingSource || ShowImdbIconSwitch;

    public bool ShowTmdbRatingRow => ShowRatingSource || ShowTmdbIconSwitch;

    public string ImdbIconLabel => ShowRatingSource ? "Icon" : "IMDb icon";

    public string TmdbIconLabel => ShowRatingSource ? "Icon" : "TMDB icon";

    /// <summary>An icon is drawn somewhere: one switched on beside a source that shows.</summary>
    public bool ShowColoredIconsSwitch => (ShowImdbIconSwitch && ImdbIconOn) || (ShowTmdbIconSwitch && TmdbIconOn)
        || (ShowPageImdbIconSwitch && PageImdbIconOn) || (ShowPageTmdbIconSwitch && PageTmdbIconOn);

    /// <summary>TMDB's ratings on title pages, in search and in the episode graph.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRatingOrder), nameof(ShowPageTmdbIconSwitch), nameof(ShowPageTmdbRatingRow), nameof(ShowColoredIconsSwitch))]
    public partial bool TmdbRatingsOn { get; set; }

    partial void OnTmdbRatingsOnChanged(bool value) => SaveRatings(r => r with { Tmdb = value }, v => TmdbRatingsOn = v, value);

    /// <summary>IMDb's ratings on title pages, in search and in the episode graph.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRatingOrder), nameof(ShowPageImdbIconSwitch), nameof(ShowPageImdbRatingRow), nameof(ShowColoredIconsSwitch))]
    public partial bool ImdbRatingsOn { get; set; }

    partial void OnImdbRatingsOnChanged(bool value) => SaveRatings(r => r with { Imdb = value }, v => ImdbRatingsOn = v, value);

    /// <summary>TMDB's ratings on cards.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRatingOrder), nameof(ShowTmdbIconSwitch), nameof(ShowTmdbRatingRow), nameof(ShowColoredIconsSwitch))]
    public partial bool CardTmdbOn { get; set; }

    partial void OnCardTmdbOnChanged(bool value) => SaveRatings(r => r with { CardTmdb = value }, v => CardTmdbOn = v, value);

    /// <summary>IMDb's ratings on cards.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRatingOrder), nameof(ShowImdbIconSwitch), nameof(ShowImdbRatingRow), nameof(ShowColoredIconsSwitch))]
    public partial bool CardImdbOn { get; set; }

    partial void OnCardImdbOnChanged(bool value) => SaveRatings(r => r with { CardImdb = value }, v => CardImdbOn = v, value);

    /// <summary>The TMDB icon on title pages, in search and in the episode graph.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowColoredIconsSwitch))]
    public partial bool PageTmdbIconOn { get; set; }

    partial void OnPageTmdbIconOnChanged(bool value) => SaveRatings(r => r with { PageTmdbIcon = value }, v => PageTmdbIconOn = v, value);

    /// <summary>The IMDb icon on title pages, in search and in the episode graph.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowColoredIconsSwitch))]
    public partial bool PageImdbIconOn { get; set; }

    partial void OnPageImdbIconOnChanged(bool value) => SaveRatings(r => r with { PageImdbIcon = value }, v => PageImdbIconOn = v, value);

    /// <summary>Vote counts on title pages and in search.</summary>
    [ObservableProperty]
    public partial bool PageVoteCounts { get; set; }

    partial void OnPageVoteCountsChanged(bool value) => SaveRatings(r => r with { PageVoteCounts = value }, v => PageVoteCounts = v, value);

    [ObservableProperty]
    public partial bool ContinueWatchingRatings { get; set; }

    partial void OnContinueWatchingRatingsChanged(bool value) => SaveRatings(r => r with { ContinueWatching = value }, v => ContinueWatchingRatings = v, value);

    [ObservableProperty]
    public partial bool RecentlyAddedRatings { get; set; }

    partial void OnRecentlyAddedRatingsChanged(bool value) => SaveRatings(r => r with { RecentlyAdded = value }, v => RecentlyAddedRatings = v, value);

    [ObservableProperty]
    public partial bool MovieRatings { get; set; }

    partial void OnMovieRatingsChanged(bool value) => SaveRatings(r => r with { Movies = value }, v => MovieRatings = v, value);

    [ObservableProperty]
    public partial bool ShowsRatings { get; set; }

    partial void OnShowsRatingsChanged(bool value) => SaveRatings(r => r with { Shows = value }, v => ShowsRatings = v, value);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowColoredIconsSwitch))]
    public partial bool TmdbIconOn { get; set; }

    partial void OnTmdbIconOnChanged(bool value) => SaveRatings(r => r with { TmdbIcon = value }, v => TmdbIconOn = v, value);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowColoredIconsSwitch))]
    public partial bool ImdbIconOn { get; set; }

    partial void OnImdbIconOnChanged(bool value) => SaveRatings(r => r with { ImdbIcon = value }, v => ImdbIconOn = v, value);

    [ObservableProperty]
    public partial bool ColoredIconsOn { get; set; }

    partial void OnColoredIconsOnChanged(bool value) => SaveRatings(r => r with { ColoredIcons = value }, v => ColoredIconsOn = v, value);

    [ObservableProperty]
    public partial bool ShowVoteCounts { get; set; }

    partial void OnShowVoteCountsChanged(bool value) => SaveRatings(r => r with { ShowVoteCounts = value }, v => ShowVoteCounts = v, value);
    /// <summary>Titles can be rated on this PC: the switches about those ratings show.</summary>
    [ObservableProperty]
    public partial bool CanRate { get; private set; }

    /// <summary>The rating given on this PC, on cards.</summary>
    [ObservableProperty]
    public partial bool CardMyRating { get; set; }

    partial void OnCardMyRatingChanged(bool value) => SaveRatings(r => r with { MyRating = value }, v => CardMyRating = v, value);

    /// <summary>Episodes can be rated too.</summary>
    [ObservableProperty]
    public partial bool RateEpisodes { get; set; }

    partial void OnRateEpisodesChanged(bool value) =>
        SaveChoice(s => s with { RateEpisodes = value }, v => RateEpisodes = v, value, !value);

    private void SaveRatings(Func<RatingVisibility, RatingVisibility> change, Action<bool> show, bool value) =>
        SaveChoice(s => s with { Ratings = change(s.Ratings) }, show, value, !value);

    /// <summary>OMDb answers a viewer through the owner's key.</summary>
    public bool ShowOmdbKey => ShowsOwnerParts;

    [ObservableProperty]
    public partial string OmdbKey { get; set; } = "";

    /// <summary>The key is shown as dots until this is on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OmdbKeyMask), nameof(RevealOmdbKeyText))]
    public partial bool RevealOmdbKey { get; set; }

    public string RevealOmdbKeyText => RevealOmdbKey ? "Hide" : "Show";

    /// <summary>As <see cref="KeyMask"/>.</summary>
    public char OmdbKeyMask => RevealOmdbKey ? default : '•';

    /// <summary>As <see cref="KeyStatus"/>.</summary>
    [ObservableProperty]
    public partial string OmdbKeyStatus { get; private set; } = "";

    public string OmdbHelpLinkText => "Get a free key";

    partial void OnOmdbKeyChanged(string value)
    {
        _omdbEdits++;
        OmdbKeyStatus = OmdbClient.NormalizeKey(value) == _savedOmdbKey ? "" : NotSavedYet;
    }

    [RelayCommand]
    private async Task SaveOmdbKeyAsync()
    {
        var key = OmdbClient.NormalizeKey(OmdbKey);
        if (key.Length > 0 && !OmdbClient.IsValidFormat(key))
        {
            OmdbKeyStatus = "Paste the OMDb API key on its own.";
            return;
        }

        var saved = Update(s => s with { OmdbKey = key.Length == 0 ? null : key });

        OmdbKey = key;
        OmdbKeyStatus = KeyStatusAfter(key, saved);
        ReadSavedKeys();
        if (saved) _keySaved?.Invoke();
        if (saved && key.Length > 0 && _verifyOmdbKey is { } verify)
            await VerifyOmdbKeyAsync(verify, key);
    }

    private async Task VerifyOmdbKeyAsync(Func<string, CancellationToken, Task<KeyCheckResult>> verify, string key)
    {
        var edits = _omdbEdits;
        OmdbKeyStatus = "Checking key…";
        KeyCheckResult check;
        try
        {
            check = await verify(key, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Verifying the OMDb key failed: {e.GetType().Name}");
            check = new KeyCheckResult(KeyCheckStatus.Error);
        }

        if (edits != _omdbEdits) return;

        OmdbKeyStatus = check.Status switch
        {
            KeyCheckStatus.Valid => "Saved and verified",
            KeyCheckStatus.Rejected => "Saved, but OMDb rejected this key.",
            KeyCheckStatus.Offline => "Saved (couldn't reach OMDb to check it).",
            KeyCheckStatus.InvalidFormat => "Paste the OMDb API key on its own.",
            _ => check.Message is { } msg ? $"Saved ({msg})" : "Saved",
        };
    }

    private void ReadSavedKeys()
    {
        try
        {
            var current = _settings.Load();
            (_savedTmdbKey, _savedOmdbKey) = (current.TmdbKey ?? "", current.OmdbKey ?? "");
            _savedKeys = (current.HasTmdbKey, current.HasOmdbKey);
            _findsTitles = current.CanFindTitles;
            _imdbRatings = current.HasImdbRatings;
            ShowSources(current);
            TitlePage.Show(current);
        }
        catch (SettingsUnreadableException)
        {
            return; // Update said so already
        }

        OnPropertyChanged(nameof(ShowRatingSource));
        OnPropertyChanged(nameof(ShowRatingOrder));
        OnPropertyChanged(nameof(ShowTmdbIconSwitch));
        OnPropertyChanged(nameof(ShowImdbIconSwitch));
        OnPropertyChanged(nameof(ShowImdbRatingRow));
        OnPropertyChanged(nameof(ShowTmdbRatingRow));
        OnPropertyChanged(nameof(ShowPageTmdbIconSwitch));
        OnPropertyChanged(nameof(ShowPageImdbIconSwitch));
        OnPropertyChanged(nameof(ShowPageImdbRatingRow));
        OnPropertyChanged(nameof(ShowPageTmdbRatingRow));
        OnPropertyChanged(nameof(ImdbIconLabel));
        OnPropertyChanged(nameof(TmdbIconLabel));
        OnPropertyChanged(nameof(ShowColoredIconsSwitch));
        OnPropertyChanged(nameof(ShowImdbCredit));
        OnPropertyChanged(nameof(KeyGuideCloseText));
        OnPropertyChanged(nameof(SourceOrder));
        OnPropertyChanged(nameof(HasSourceOrder));
        RefreshNavigation();
    }

    [RelayCommand]
    private void OpenOmdbHelp() => OpenInBrowser(OmdbHelpUrl);

    public bool ShowImdbCredit => _savedKeys.Omdb;

    public string ImdbCredit => "Ratings from IMDb via OMDb.";

    // ---- Player ----

    public TrackPreferencesViewModel TrackPreferences { get; }

    private void SaveTrackPreference(Func<PlaybackTracks, PlaybackTracks> change, Action<TrackOption?> show, TrackOption? tried, TrackOption? before) =>
        SaveChoice(s => s with { PlaybackTracks = change(s.PlaybackTracks ?? new()) }, show, tried, before);

    public string BrowseLabel => "Other program…";

    /// <summary>The players that can play here, the app's own first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MpvIconPath), nameof(MpcIconPath), nameof(VlcIconPath), nameof(ShowBuiltInPlayer))]
    public partial IReadOnlyList<PlayerInfo> Players { get; private set; } = [];

    /// <summary>Where a player was found: its program file, or that it is a Microsoft Store app. Empty for the app's own.</summary>
    public static string PlaceOf(PlayerInfo player) => player.Id == PlayerDetector.BuiltInId ? ""
        : StoreApp.AppIdOf(player.ExePath) is null ? player.ExePath
        : "Microsoft Store app";

    /// <summary><see cref="PlaceOf"/> for bindings.</summary>
    public static readonly IValueConverter PlayerPlace = new FuncValueConverter<PlayerInfo?, string>(p => p is null ? "" : PlaceOf(p));

    /// <summary>The detected player in use. Null when a program from the browse dialog is, or none was found.</summary>
    [ObservableProperty]
    public partial PlayerInfo? SelectedPlayer { get; set; }

    /// <summary>The active program or a message when the picker has no selection.</summary>
    [ObservableProperty]
    public partial string PlayerStatus { get; private set; } = "";

    /// <summary>The path of the player in use.</summary>
    [ObservableProperty]
    public partial string InUseDetail { get; private set; } = "";

    partial void OnSelectedPlayerChanged(PlayerInfo? oldValue, PlayerInfo? newValue)
    {
        if (_applying || newValue is null) return;

        var saved = false;
        SaveChoice(s => s with { DefaultPlayerId = newValue.Id }, v => SelectedPlayer = v, newValue, oldValue, () => saved = true);
        if (saved) _ = LoadPlayersAsync();
    }

    [RelayCommand]
    private async Task BrowsePlayerAsync()
    {
        string? path;
        try
        {
            path = await _browsePlayer();
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Warning, $"Couldn't open the file picker: {e.Message}");
            return;
        }

        if (string.IsNullOrWhiteSpace(path)) return;

        if (Update(s => s with { DefaultPlayerId = PlayerDetector.CustomId, CustomPlayerPath = path })) await LoadPlayersAsync();
    }

    /// <summary>
    /// Finds the players and which one is in use. Not part of <see cref="PageViewModel.RefreshAsync"/>: that runs on
    /// every library change, and working out the player in use logs a warning while there is none.
    /// </summary>
    public Task LoadPlayersAsync() => _query.RunAsync(ReadPlayers, data =>
    {
        _applying = true; // showing the saved choice must not save it again
        try
        {
            _playersRead = true;
            Players = data.Detected;
            SelectedPlayer = data.InUse is { Id: not PlayerDetector.CustomId } chosen
                ? data.Detected.FirstOrDefault(p => p.Id == chosen.Id)
                : null;
            PlayerStatus = data.InUse switch
            {
                null => "No player found. Install MPC-HC, or choose a program.",
                var player when SelectedPlayer is null => player.Name,
                _ => "",
            };
            InUseDetail = data.InUse is null ? "" : PlaceOf(data.InUse);
        }
        finally
        {
            _applying = false;
        }

        RefreshNavigation();
    });

    public override void Opened()
    {
        ExpireViewStateIfDue();
        ShowWhatOthersSaved(); // the episode graph's picker and the player
        ArriveAfter(_playersRead, LoadPlayersAsync()); // a player may have been installed since
        if (ShowsEditedRatings && EditedRatings is { } ratings) _ = ratings.LoadAsync();
    }

    public override void Closed()
    {
        _closedAt = _time.GetUtcNow();
        EditedRatings?.Stop();
    }

    // Thread pool: detection reads the registry and probes install folders, which can be slow. The registry is read
    // afresh here, so a player installed while the app runs shows up when Settings opens.
    private PlayersData ReadPlayers()
    {
        _detector.Refresh();
        return new(_detector.Detect(), _detector.Resolve(_settings.Load()));
    }

    private sealed record PlayersData(IReadOnlyList<PlayerInfo> Detected, PlayerInfo? InUse);

    private bool _playersRead;

    // ---- Players opened outside the app ----

    /// <summary>Following a player needs a library file on this PC.</summary>
    public bool ShowOtherPlayers => ShowsOwnerParts;

    public string FollowTitle => "Other players";

    public string FollowLabel => "Follow players you start yourself";

    public string MpvHint => "mpv: add this line to mpv.conf, then restart mpv.";

    /// <summary>The program of the found player each line is about, for its icon. Null when none of them is on this PC.</summary>
    public string? MpvIconPath => FoundPath("mpv", PlayerDetector.MpvNetId);

    /// <inheritdoc cref="MpvIconPath"/>
    public string? MpcIconPath => FoundPath("mpc-hc", "mpc-be");

    /// <inheritdoc cref="MpvIconPath"/>
    public string? VlcIconPath => FoundPath("vlc");

    /// <summary>The program of the first of these players found on this PC. Null when none is.</summary>
    public string? FoundPath(params IEnumerable<string> ids) =>
        ids.Select(id => Players.FirstOrDefault(p => p.Id == id)?.ExePath).FirstOrDefault(path => path is not null);

    public string MpvLine => @"input-ipc-server=\\.\pipe\" + PlayerWatcher.MpvPipeName;

    public string MpcHint => "MPC-HC and MPC-BE: enable Options › Player › Web interface, then enter its port.";

    public string VlcHint => "VLC: in all settings, enable Interface › Main interfaces › Web and set a Lua password. Enter the port and password here.";

    // ---- The app's own player ----

    /// <summary>It can't play without its parts, which a copy of the app can lack.</summary>
    public bool ShowBuiltInPlayer => Players.Any(p => p.Id == PlayerDetector.BuiltInId);

    [ObservableProperty]
    public partial bool EndsAtCredits { get; set; }

    partial void OnEndsAtCreditsChanged(bool value) => SavePlayer(p => p with { EndsAtCredits = value }, v => EndsAtCredits = v, value, !value);

    [ObservableProperty]
    public partial bool ChatBubbles { get; set; }

    partial void OnChatBubblesChanged(bool value) => SaveChoice(s => s with { ChatBubbles = value }, v => ChatBubbles = v, value, !value);

    public IReadOnlyList<SkipOption> SkipOptions { get; } = [.. PlayerSettings.SkipLengths.Select(seconds => new SkipOption(seconds))];

    [ObservableProperty]
    public partial SkipOption? SelectedSkip { get; set; }

    partial void OnSelectedSkipChanged(SkipOption? oldValue, SkipOption? newValue)
    {
        if (newValue is not null) SavePlayer(p => p with { SkipSeconds = newValue.Seconds }, v => SelectedSkip = v, newValue, oldValue);
    }

    /// <summary>Only a film from another PC comes at another quality than its own.</summary>
    public bool ShowQuality => !ShowsOwnerParts;

    public IReadOnlyList<QualityPickOption> QualityOptions { get; } = [.. PlayerSettings.Qualities.Select(pick => new QualityPickOption(pick))];

    [ObservableProperty]
    public partial QualityPickOption? SelectedQuality { get; set; }

    partial void OnSelectedQualityChanged(QualityPickOption? oldValue, QualityPickOption? newValue)
    {
        if (newValue is not null) SavePlayer(p => p with { Quality = newValue.Pick }, v => SelectedQuality = v, newValue, oldValue);
    }

    private void SavePlayer<T>(Func<PlayerSettings, PlayerSettings> change, Action<T> show, T tried, T before) =>
        SaveChoice(s => s with { Player = change(s.Player) }, show, tried, before);

    /// <summary>A shared library's credits are found on its owner's PC.</summary>
    public bool ShowFindCredits => ShowsOwnerParts;

    public string FindCreditsLabel => "Detect when credits start";

    [ObservableProperty]
    public partial bool FindCredits { get; set; }

    partial void OnFindCreditsChanged(bool value) =>
        SaveChoice(s => s with { FindCredits = value }, v => FindCredits = v, value, !value);

    [ObservableProperty]
    public partial bool FollowOtherPlayers { get; set; }

    [ObservableProperty]
    public partial string MpcPort { get; set; } = "";

    [ObservableProperty]
    public partial string VlcPort { get; set; } = "";

    [ObservableProperty]
    public partial string VlcPassword { get; set; } = "";

    /// <summary>
    /// "Saved", then what the player said when the port and password were tried on it, or why they were not saved.
    /// Empty while the user edits.
    /// </summary>
    [ObservableProperty]
    public partial string FollowStatus { get; private set; } = "";

    // Counts the edits of the follow fields, so an answer that comes back after one is not shown for what was typed since.
    private int _followEdits;

    partial void OnFollowOtherPlayersChanged(bool value) =>
        SaveChoice(s => s with { FollowOtherPlayers = value }, v => FollowOtherPlayers = v, value, !value);

    partial void OnMpcPortChanged(string value) => FollowEdited();

    partial void OnVlcPortChanged(string value) => FollowEdited();

    partial void OnVlcPasswordChanged(string value) => FollowEdited();

    private void FollowEdited()
    {
        _followEdits++;
        FollowStatus = "";
    }

    [RelayCommand]
    private async Task SaveMpcAsync()
    {
        if (!TryReadPort(MpcPort, out var port)) return;

        var saved = Update(s => s with { MpcWebPort = port });
        MpcPort = port.ToString(CultureInfo.InvariantCulture);
        FollowStatus = SaveStatus(saved);
        if (saved && _followChecks is { } checks) await ShowFollowCheckAsync(ct => checks.Mpc(port, ct), port);
    }

    /// <summary>
    /// Tries what was just saved on the player, when it runs: a wrong port or password otherwise only shows as nothing
    /// being followed. A player that is not running leaves "Saved" as it is.
    /// </summary>
    private async Task ShowFollowCheckAsync(Func<CancellationToken, Task<FollowCheck?>> ask, int port)
    {
        var edits = _followEdits;
        FollowCheck? check;
        try
        {
            check = await ask(CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Trying the follow settings failed: {e.GetType().Name}");
            return;
        }

        if (check is null || edits != _followEdits) return;

        var number = port.ToString(CultureInfo.InvariantCulture);
        FollowStatus = check.Result switch
        {
            WebProbe.Answered => $"Saved. {check.Player} answered on port {number}.",
            WebProbe.WrongPassword => $"Saved. {check.Player} refused the password on port {number}. Enter the Lua password set in {check.Player}.",
            WebProbe.OtherProgram => $"Saved. Another program answered on port {number}. Enter the port set in {check.Player}.",
            _ => $"Saved. {check.Player} didn't answer on port {number}. Check that its web interface is on and uses this port.",
        };
    }

    private bool TryReadPort(string text, out int port)
    {
        if (PortNumber.TryRead(text, out port)) return true;

        FollowStatus = PortNumber.Problem;
        return false;
    }

    private string SaveStatus(bool saved) => _readFailed ? UnreadableMessage : saved ? "Saved" : "Couldn't save. See the status panel.";

    [RelayCommand]
    private async Task SaveVlcAsync()
    {
        if (!TryReadPort(VlcPort, out var port)) return;

        var password = VlcPassword.Trim();
        var saved = Update(s => s with { VlcWebPort = port, VlcWebPassword = password.Length == 0 ? null : password });
        VlcPort = port.ToString(CultureInfo.InvariantCulture);
        VlcPassword = password;
        FollowStatus = SaveStatus(saved);
        if (saved && _followChecks is { } checks) await ShowFollowCheckAsync(ct => checks.Vlc(port, password, ct), port);
    }

    // ---- Display ----

    public string DisplayTitle => "Display";

    public string GrowLabel => "Grow text and posters with window size";

    /// <summary>The size of text and controls. Saving it resizes the app at once (Sizing.UiSizeController).</summary>
    public IReadOnlyList<UiSizeOption> UiSizeOptions { get; } =
        Sizing.UiSizes.UiSizeChoices.Select(p => new UiSizeOption(p, $"{p}%")).ToList();

    public IReadOnlyList<ThemeOption> ThemeOptions { get; } =
    [
        new(Appearance.DefaultId, ThemeOption.DefaultLabel(null)),
        new(Appearance.LightId, "Light"),
        new(Appearance.DarkId, "Dark"),
        new(Appearance.StarPlatinumId, "Star Platinum"),
        new(Appearance.HazeId, "Purple Haze"),
        new(Appearance.GruvboxId, "Hierophant Green"),
    ];

    // Default names the mode Windows is in now, and follows it when Windows switches.
    private void FollowWindowsMode()
    {
        if (Avalonia.Application.Current?.PlatformSettings is not { } platform) return;

        void Show() => ThemeOptions[0].Label = ThemeOption.DefaultLabel(platform.GetColorValues().ThemeVariant);
        Show();
        platform.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(Show);
    }

    [ObservableProperty]
    public partial ThemeOption? SelectedTheme { get; set; }

    partial void OnSelectedThemeChanged(ThemeOption? oldValue, ThemeOption? newValue)
    {
        foreach (var option in ThemeOptions) option.IsSelected = ReferenceEquals(option, newValue);
        if (newValue is not null) SaveChoice(s => s with { ThemeId = newValue.Id }, v => SelectedTheme = v, newValue, oldValue);
    }

    [RelayCommand]
    private void PickTheme(ThemeOption? option)
    {
        if (option is not null) SelectedTheme = option;
    }

    [ObservableProperty]
    public partial UiSizeOption? SelectedUiSize { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TileSizeLabel))]
    [NotifyPropertyChangedFor(nameof(CanResetTileSize))]
    public partial double TileSizePercent { get; set; } = 100;

    public string TileSizeLabel => $"{Math.Round(TileSizePercent).ToString("0", CultureInfo.InvariantCulture)}%";

    public bool CanResetTileSize => Math.Abs(TileSizePercent - 100) >= 1;

    [RelayCommand]
    private void ResetTileSize() => TileSizePercent = 100;

    [ObservableProperty]
    public partial bool GrowWithWindow { get; set; }

    partial void OnSelectedUiSizeChanged(UiSizeOption? oldValue, UiSizeOption? newValue)
    {
        foreach (var option in UiSizeOptions) option.IsSelected = ReferenceEquals(option, newValue);
        if (newValue is not null) SaveChoice(s => s with { UiSizePercent = newValue.Percent }, v => SelectedUiSize = v, newValue, oldValue);
    }

    [RelayCommand]
    private void PickUiSize(UiSizeOption? option)
    {
        if (option is not null) SelectedUiSize = option;
    }

    partial void OnTileSizePercentChanged(double oldValue, double newValue)
    {
        var percent = Math.Clamp((int)Math.Round(newValue), Sizing.UiSizes.MinPosterSizePercent, Sizing.UiSizes.MaxPosterSizePercent);
        SaveChoice(s => s with { PosterSizePercent = percent }, v => TileSizePercent = v, newValue, oldValue);
    }

    // ---- Collection tiles ----

    /// <summary>The default folder colour. Each collection can have its own.</summary>
    public CollectionLookEditor CollectionTiles { get; }

    [RelayCommand]
    private void ResetCollectionTiles() => CollectionTiles.Reset();

    private void SaveCollectionTiles()
    {
        var before = _savedCollectionTiles;
        var tried = CollectionTiles.Look;
        if (tried == before) return;

        SaveChoice(s => s with { CollectionTiles = tried }, CollectionTiles.Show, tried, before, () => _savedCollectionTiles = tried);
        RefreshNavigation();
    }

    public string ScrollLabel => "Scroll long text";

    [ObservableProperty]
    public partial bool ScrollLongText { get; set; }

    partial void OnScrollLongTextChanged(bool value) =>
        SaveChoice(s => s with { ScrollLongText = value }, v => ScrollLongText = v, value, !value);

    public string ShowSeriesEpisodeCountsLabel => "Show episode counts on tiles";

    [ObservableProperty]
    public partial bool ShowSeriesEpisodeCounts { get; set; }

    partial void OnShowSeriesEpisodeCountsChanged(bool value) =>
        SaveChoice(s => s with { ShowSeriesEpisodeCounts = value }, v => ShowSeriesEpisodeCounts = v, value, !value);

    partial void OnGrowWithWindowChanged(bool value) =>
        SaveChoice(s => s with { GrowWithWindow = value }, v => GrowWithWindow = v, value, !value);

    // ---- Saved ----

    /// <summary>The Saved list is the owner's: a viewer has none.</summary>
    private bool HasSavedList => ShowsOwnerParts;

    public IReadOnlyList<SavedRemovalOption> SavedRemovalOptions { get; }

    [ObservableProperty]
    public partial SavedRemovalOption? SelectedMovieRemoval { get; set; }

    partial void OnSelectedMovieRemovalChanged(SavedRemovalOption? oldValue, SavedRemovalOption? newValue)
    {
        if (newValue is null || oldValue is null || newValue == oldValue) return;

        SaveChoice(s => s with { Saved = s.Saved with { Movies = newValue.Value } }, v => SelectedMovieRemoval = v, newValue, oldValue);
    }

    [ObservableProperty]
    public partial SavedRemovalOption? SelectedShowRemoval { get; set; }

    partial void OnSelectedShowRemovalChanged(SavedRemovalOption? oldValue, SavedRemovalOption? newValue)
    {
        if (newValue is null || oldValue is null || newValue == oldValue) return;

        SaveChoice(s => s with { Saved = s.Saved with { Shows = newValue.Value } }, v => SelectedShowRemoval = v, newValue, oldValue);
    }

    // ---- Archive ----

    public string ArchiveDeletedLabel => "Move to Archive when files are deleted";

    [ObservableProperty]
    public partial bool ArchiveDeleted { get; set; }

    partial void OnArchiveDeletedChanged(bool value) =>
        SaveChoice(s => s with { ArchiveDeleted = value }, v => ArchiveDeleted = v, value, !value);

    // ---- Anti-spoiler ----

    public string AntiSpoilerTitle => "Anti-spoiler";

    public string ShowCastEpisodeCountLabel => "Show episode count in cast";

    [ObservableProperty]
    public partial bool ShowCastEpisodeCount { get; set; }

    partial void OnShowCastEpisodeCountChanged(bool value) =>
        SaveChoice(s => s with { ShowCastEpisodeCount = value }, v => ShowCastEpisodeCount = v, value, !value);

    /// <summary>Some question or reminder was answered with "Don't ask again".</summary>
    [ObservableProperty]
    public partial bool SkipsQuestions { get; private set; }

    /// <summary>Brings every such question back.</summary>
    [RelayCommand]
    private void AskAgain() => Update(s => s.AskAgain());

    public string ShowEpisodeFramesLabel => "Show episode frames on a show's page";

    [ObservableProperty]
    public partial bool ShowEpisodeFrames { get; set; }

    partial void OnShowEpisodeFramesChanged(bool value) =>
        SaveChoice(s => s with { ShowEpisodeFrames = value }, v => ShowEpisodeFrames = v, value, !value);

    // ---- Performance ----

    public string PerformanceTitle => "Performance";

    public string LowSpecLabel => "Low-spec mode";

    public string StillMotionLabel => "No animations or shadows";

    public string DisableSmoothScrollingLabel => "Disable smooth scrolling";

    public string LightPostersLabel => "Use less memory for posters";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScrollLongText))]
    public partial bool LowSpecOn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScrollLongText))]
    public partial bool StillMotion { get; set; }

    [ObservableProperty]
    public partial bool DisableSmoothScrolling { get; set; }

    [ObservableProperty]
    public partial bool LightPosters { get; set; }

    /// <summary>Text can scroll: low-spec mode isn't keeping everything still.</summary>
    public bool CanScrollLongText => !(LowSpecOn && StillMotion);

    partial void OnLowSpecOnChanged(bool value) =>
        SaveChoice(s => s with { LowSpec = s.LowSpec with { On = value } }, v => LowSpecOn = v, value, !value);

    partial void OnStillMotionChanged(bool value) =>
        SaveChoice(s => s with { LowSpec = s.LowSpec with { StillMotion = value } }, v => StillMotion = v, value, !value);

    partial void OnDisableSmoothScrollingChanged(bool value) =>
        SaveChoice(s => s with { LowSpec = s.LowSpec with { DisableSmoothScrolling = value } },
            v => DisableSmoothScrolling = v, value, !value);

    partial void OnLightPostersChanged(bool value) =>
        SaveChoice(s => s with { LowSpec = s.LowSpec with { LightPosters = value } }, v => LightPosters = v, value, !value);

    public string AwakeTitle => "Don't sleep while";

    public string AwakeStreamingLabel => "Someone streams or downloads";

    public string AwakeSharingLabel => "Sharing is on";

    public string AwakePlayingLabel => "Something is playing";

    public string AwakeOpenLabel => "ReelCabin is open or in the tray";

    public string AwakeHint => "The screen can still turn off.";

    /// <summary>Nobody streams from a PC that shows someone else's library.</summary>
    public bool CanShare => ShowsOwnerParts;

    [ObservableProperty]
    public partial bool AwakeWhileStreaming { get; set; }

    [ObservableProperty]
    public partial bool AwakeWhileSharing { get; set; }

    [ObservableProperty]
    public partial bool AwakeWhilePlaying { get; set; }

    [ObservableProperty]
    public partial bool AwakeWhileOpen { get; set; }

    partial void OnAwakeWhileStreamingChanged(bool value) =>
        SaveChoice(s => s with { KeepAwake = s.KeepAwake with { Streaming = value } }, v => AwakeWhileStreaming = v, value, !value);

    partial void OnAwakeWhileSharingChanged(bool value) =>
        SaveChoice(s => s with { KeepAwake = s.KeepAwake with { Sharing = value } }, v => AwakeWhileSharing = v, value, !value);

    partial void OnAwakeWhilePlayingChanged(bool value) =>
        SaveChoice(s => s with { KeepAwake = s.KeepAwake with { Playback = value } }, v => AwakeWhilePlaying = v, value, !value);

    partial void OnAwakeWhileOpenChanged(bool value) =>
        SaveChoice(s => s with { KeepAwake = s.KeepAwake with { AppOpen = value } }, v => AwakeWhileOpen = v, value, !value);

    private KeepAwakeSettings ChosenAwake => new()
    {
        Streaming = AwakeWhileStreaming, Sharing = AwakeWhileSharing, Playback = AwakeWhilePlaying, AppOpen = AwakeWhileOpen,
    };

    // ---- Shortcuts ----

    public IReadOnlyList<ShortcutGroup> ShortcutGroups => ShowsOwnerParts ? Shortcuts.Groups : [.. Shortcuts.Groups.Where(g => !g.OwnerOnly)];

    // ---- About ----

    public string AppName => "ReelCabin";

    public string Version { get; } = $"Version {AppVersion.Running}";

    public string TmdbAttribution => Attribution;

    /// <summary>Ask GitHub once a day whether a newer release exists.</summary>
    [ObservableProperty]
    public partial bool CheckForUpdates { get; set; }

    partial void OnCheckForUpdatesChanged(bool value) =>
        SaveChoice(s => s with { CheckForUpdates = value }, v => CheckForUpdates = v, value, !value);

    private static (bool Tmdb, bool Imdb) DefaultRatingSources(bool hasTmdb, bool hasImdb) =>
        hasImdb ? (Tmdb: false, Imdb: true)
        : hasTmdb ? (Tmdb: true, Imdb: false)
        : (Tmdb: false, Imdb: false);

    /// <summary>Puts every choice back to its default, with an Undo. The keys, folders and what is shared stay.</summary>
    [RelayCommand]
    private void ResetToDefaults()
    {
        AppSettings? before = null;
        var reset = ReplaceChoices(s =>
        {
            before = s;
            var (tmdb, imdb) = DefaultRatingSources(s.HasTmdbKey, s.HasImdbRatings);
            return Defaults with { Ratings = Defaults.Ratings with { Tmdb = tmdb, Imdb = imdb, CardTmdb = tmdb, CardImdb = imdb } };
        });
        if (!reset || before is not { } old) return;

        _notice.Show("Settings reset", () =>
        {
            ReplaceChoices(_ => old);
            return Task.CompletedTask;
        });
    }

    /// <summary>Saves the choices of the settings <paramref name="from"/> gives and shows them. Everything else saved stays.</summary>
    private bool ReplaceChoices(Func<AppSettings, AppSettings> from)
    {
        AppSettings? now = null;
        if (!Update(s =>
        {
            var choices = from(s);
            return now = s with
            {
                ThemeId = choices.ThemeId,
                UiSizePercent = choices.UiSizePercent,
                GrowWithWindow = choices.GrowWithWindow,
                PosterSizePercent = choices.PosterSizePercent,
                ScrollLongText = choices.ScrollLongText,
                ShowSeriesEpisodeCounts = choices.ShowSeriesEpisodeCounts,
                CollectionTiles = choices.CollectionTiles,
                ShowCastEpisodeCount = choices.ShowCastEpisodeCount,
                ShowEpisodeFrames = choices.ShowEpisodeFrames,
                RateEpisodes = choices.RateEpisodes,
                TitlePage = choices.TitlePage,
                Saved = choices.Saved,
                ArchiveDeleted = choices.ArchiveDeleted,
                RatingSource = choices.RatingSource,
                GridRatings = choices.GridRatings,
                Ratings = choices.Ratings,
                LowSpec = choices.LowSpec,
                KeepAwake = choices.KeepAwake,
                CheckForUpdates = choices.CheckForUpdates,
                PlaybackTracks = choices.PlaybackTracks,
                Player = s.Player.WithChoicesOf(choices.Player) with { EndsAtCredits = choices.Player.EndsAtCredits },
                ChatBubbles = choices.ChatBubbles,
                FindCredits = choices.FindCredits,
                FollowOtherPlayers = choices.FollowOtherPlayers,
                MpcWebPort = choices.MpcWebPort,
                VlcWebPort = choices.VlcWebPort,
                VlcWebPassword = choices.VlcWebPassword,
                DefaultPlayerId = choices.DefaultPlayerId,
                CustomPlayerPath = choices.CustomPlayerPath,
            };
        }) || now is not { } saved)
        {
            SaveProblem = _readFailed ? UnreadableMessage : NotSavedMessage;
            return false;
        }

        ShowChoices(saved);
        FollowStatus = "";
        RefreshNavigation();
        if (Players.Count > 0) _ = LoadPlayersAsync();
        return true;
    }

    private void ShowPlayerChoices(PlayerSettings saved)
    {
        EndsAtCredits = saved.EndsAtCredits;
        SelectedSkip = SkipOptions.First(o => o.Seconds == saved.SkipSeconds);
        SelectedQuality = QualityOptions.First(o => o.Pick == saved.Quality);
    }

    // Showing the saved choices must not save them again.
    private void ShowChoices(AppSettings saved)
    {
        _applying = true;
        try
        {
            TmdbRatingsFirst = saved.RatingSource == RatingSource.Tmdb;
            TmdbRatingsOn = saved.Ratings.Tmdb;
            ImdbRatingsOn = saved.Ratings.Imdb;
            CardTmdbOn = saved.Ratings.CardsShowTmdb;
            CardImdbOn = saved.Ratings.CardsShowImdb;
            PageTmdbIconOn = saved.Ratings.PagesShowTmdbIcon;
            PageImdbIconOn = saved.Ratings.PagesShowImdbIcon;
            PageVoteCounts = saved.Ratings.PagesShowVoteCounts;
            ContinueWatchingRatings = saved.Ratings.ContinueWatching;
            RecentlyAddedRatings = saved.Ratings.RecentlyAdded;
            MovieRatings = saved.Ratings.Movies;
            ShowsRatings = saved.Ratings.Shows;
            TmdbIconOn = saved.Ratings.TmdbIcon;
            ImdbIconOn = saved.Ratings.ImdbIcon;
            ColoredIconsOn = saved.Ratings.ColoredIcons;
            ShowVoteCounts = saved.Ratings.ShowVoteCounts;
            CardMyRating = saved.Ratings.MyRating;
            RateEpisodes = saved.RateEpisodes;
            SelectedGrid = GridOptions.First(o => o.Value == saved.GridRatings);
            ShowPlayerChoices(saved.Player.Kept());
            ChatBubbles = saved.ChatBubbles;
            FindCredits = saved.FindCredits;
            FollowOtherPlayers = saved.FollowOtherPlayers;
            MpcPort = saved.MpcWebPort.ToString(CultureInfo.InvariantCulture);
            VlcPort = saved.VlcWebPort.ToString(CultureInfo.InvariantCulture);
            VlcPassword = saved.VlcWebPassword ?? "";
            SelectedUiSize = UiSizeOptions.FirstOrDefault(o => o.Percent == saved.UiSizePercent)
                ?? UiSizeOptions.First(o => o.Percent == 100);
            SelectedTheme = ThemeOptions.FirstOrDefault(o => o.Id == saved.ThemeId) ?? ThemeOptions[0];
            TileSizePercent = Sizing.UiSizes.EffectivePosterSizePercent(saved);
            GrowWithWindow = saved.GrowWithWindow;
            ScrollLongText = saved.ScrollLongText;
            ShowSeriesEpisodeCounts = saved.ShowSeriesEpisodeCounts;
            ShowCastEpisodeCount = saved.ShowCastEpisodeCount;
            ShowEpisodeFrames = saved.ShowEpisodeFrames;
            TitlePage.Show(saved);
            SelectedMovieRemoval = SavedRemovalOptions.First(o => o.Value == saved.Saved.Movies);
            SelectedShowRemoval = SavedRemovalOptions.First(o => o.Value == saved.Saved.Shows);
            ArchiveDeleted = saved.ArchiveDeleted;
            LowSpecOn = saved.LowSpec.On;
            StillMotion = saved.LowSpec.StillMotion;
            DisableSmoothScrolling = saved.LowSpec.DisableSmoothScrolling;
            LightPosters = saved.LowSpec.LightPosters;
            AwakeWhileStreaming = saved.KeepAwake.Streaming;
            AwakeWhileSharing = saved.KeepAwake.Sharing;
            AwakeWhilePlaying = saved.KeepAwake.Playback;
            AwakeWhileOpen = saved.KeepAwake.AppOpen;
            CheckForUpdates = saved.CheckForUpdates;
            _savedCollectionTiles = saved.CollectionTiles ?? new();
            CollectionTiles.Show(_savedCollectionTiles);
            var tracks = saved.PlaybackTracks ?? new();
            TrackPreferences.Audio = TrackPreferences.AudioOptions.FirstOrDefault(o => o.Code == tracks.AudioLanguage) ?? TrackPreferences.AudioOptions[0];
            TrackPreferences.Subtitles = TrackPreferences.SubtitleOptions.FirstOrDefault(o => o.Code == tracks.Subtitles) ?? TrackPreferences.SubtitleOptions[0];
            SelectedPlayer = null; // found again by LoadPlayersAsync
        }
        finally
        {
            _applying = false;
        }
    }

    // ---- Title page ----

    /// <summary>The fields a title's page shows.</summary>
    public TitlePageFieldsViewModel TitlePage { get; }

    private void SaveTitlePage(Func<TitlePageSettings, TitlePageSettings> change, Action<bool> show, bool tried) =>
        SaveChoice(s => s with { TitlePage = change(s.TitlePage) }, show, tried, !tried);

    // ---- Saving ----

    /// <summary>Why the switch or choice just changed went back to what it was. Null once a save works.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveProblem))]
    public partial string? SaveProblem { get; private set; }

    public bool HasSaveProblem => SaveProblem is not null;

    /// <summary>
    /// Saves a switch or a choice the page shows changed already, from <paramref name="before"/> to
    /// <paramref name="tried"/>. When the save fails, the page goes back to the saved value and says why. The keys and
    /// ports have status lines of their own.
    /// </summary>
    /// <param name="show">Sets the property the control is bound to.</param>
    private void SaveChoice<T>(Func<AppSettings, AppSettings> change, Action<T> show, T tried, T before, Action? saved = null)
    {
        if (_applying) return;

        if (Update(change))
        {
            saved?.Invoke();
            return;
        }

        SaveProblem = _readFailed ? UnreadableMessage : NotSavedMessage;
        Show(show, before);

        // The control is still writing its new value here, and its binding hands on a value only when it differs
        // from the last one it handed on, which is the saved one. So once the write is done the binding is given
        // the value that was tried and then the saved one, and the control follows.
        Dispatcher.UIThread.Post(() =>
        {
            Show(show, tried);
            Show(show, before);
        });
    }

    // Showing a value must not save it.
    private void Show<T>(Action<T> show, T value)
    {
        _applying = true;
        try
        {
            show(value);
        }
        finally
        {
            _applying = false;
        }
    }

    // Reads the file again, so a change made elsewhere is kept. False when the file can't be read (then nothing is
    // written: saving defaults over it would lose the key) or can't be written.
    private bool Update(Func<AppSettings, AppSettings> change)
    {
        _readFailed = false;
        try
        {
            _settings.Update(change);
            SaveProblem = null;
            return true;
        }
        catch (SettingsUnreadableException e)
        {
            _readFailed = true;
            _hub.Log(ActivityLevel.Error, $"Couldn't read settings: {e.Message}", "Close any program that has settings.json open, then restart ReelCabin.");
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't save settings: {e.Message}", "Make sure you can write to the ReelCabin data folder.");
            return false;
        }
    }
}

/// <summary>Tries the saved follow settings on a running player. Each gives null when its player is not running.</summary>
/// <param name="Vlc">Port and password.</param>
/// <param name="Mpc">Port.</param>
public sealed record FollowChecks(
    Func<int, string, CancellationToken, Task<FollowCheck?>> Vlc,
    Func<int, CancellationToken, Task<FollowCheck?>> Mpc)
{
    /// <summary>Asks the players on this PC.</summary>
    public static FollowChecks ThisPc { get; } = new(PlayerWatcher.CheckVlcAsync, PlayerWatcher.CheckMpcAsync);
}

public sealed partial class UiSizeOption : ObservableObject
{
    public UiSizeOption(int percent, string label)
    {
        Percent = percent;
        Label = label;
    }

    public int Percent { get; }

    public string Label { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed partial class ThemeOption : ObservableObject
{
    public ThemeOption(string id, string label)
    {
        Id = id;
        Label = label;
    }

    public string Id { get; }

    [ObservableProperty]
    public partial string Label { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public static string DefaultLabel(Avalonia.Platform.PlatformThemeVariant? windows) => windows switch
    {
        Avalonia.Platform.PlatformThemeVariant.Light => "Default (Light)",
        Avalonia.Platform.PlatformThemeVariant.Dark => "Default (Dark)",
        _ => "Default",
    };
}

/// <summary>A source the episode graph can colour its cells with.</summary>
public sealed record GridOption(GridRatings Value, string Label);

public sealed record SkipOption(int Seconds)
{
    public string Label => $"{Seconds} seconds";
}

/// <param name="Pick">One of <see cref="PlayerSettings.Qualities"/>.</param>
public sealed record QualityPickOption(string Pick)
{
    public string Label => Pick switch
    {
        QualityPick.Auto => "Auto",
        QualityPick.Original => "Original",
        _ => Pick,
    };
}

/// <summary>A choice of when a saved title leaves the Saved list.</summary>
public sealed record SavedRemovalOption(SavedRemoval Value, string Label)
{
    public static string LabelOf(SavedRemoval value) => value switch
    {
        SavedRemoval.Downloaded => "When downloaded",
        SavedRemoval.Started => "When started",
        SavedRemoval.Watched => "When watched",
        _ => "Never",
    };
}

/// <summary>A part of the Settings page another page can send the viewer to.</summary>
public enum SettingsPart { TmdbKey, OmdbKey, ImdbPack }
