using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The title page. For a library title: poster, description, rating, year, the Play or Resume button naming the player,
/// seasons and episodes with their watched state, and the display-only edits (rename, hide, mark watched, fix match)
/// plus the explicit "Delete from disk". For an online title (<see cref="Online"/>): the same header with a
/// "Not in library" tag and nothing to play or edit. Every library read and write runs on the thread pool. The
/// shell refreshes the page whenever the library changes.
/// </summary>
public sealed partial class TitleViewModel : PageViewModel, IServerPage
{
    public const string NotInLibraryTag = "Not in library";

    private readonly TitleServices _s;
    private readonly TitleNavigation _nav;
    private readonly int _titleId;
    private readonly int _tmdbId;
    private readonly TitleKind _onlineKind;
    private readonly BackgroundQuery _query;
    private readonly BackgroundQuery _previewQuery;
    private readonly BackgroundQuery _relocateQuery;
    private bool _pickedByHand;
    private bool _closed;
    private readonly Lazy<string?> _player;
    private readonly Lazy<IReadOnlyList<PlayerChoice>> _players;
    private string? _playerName;
    private bool _playerKnown;
    private int? _playFileId;
    private TitleKind _kind;
    private IReadOnlyList<(int FileId, bool Watched)> _files = [];
    private bool _showMarked; // the show's own watched mark. Its episodes say what each of them is
    private bool _movieWatched; // the movie's mark, which outlives the copy it was watched on
    private bool _anyProgress; // something of the title is watched or started, so "Reset progress" changes something
    private string? _posterPath;
    private (RatingVisibility Visibility, RatingSource Lead, TitleFields Fields)? _onlineLook;
    private bool _headerLoaded;
    private Dictionary<(TargetKind, int), EditableItem> _items = [];
    private int? _chosenSeason; // the season number the viewer picked. Null until they pick one
    private SeasonItem? _selected;
    private EpisodeItem? _nextItem;
    private bool _graphCanLoad;

    /// <summary>A page for a title in the library.</summary>
    public TitleViewModel(int titleId, TitleServices services, TitleNavigation navigation)
        : this(titleId, 0, TitleKind.Movie, online: false, services, navigation)
    {
    }

    private TitleViewModel(int titleId, int tmdbId, TitleKind kind, bool online, TitleServices services, TitleNavigation navigation)
        : base("Title")
    {
        _s = services;
        _nav = navigation;
        _titleId = titleId;
        _tmdbId = tmdbId;
        _onlineKind = kind;
        _kind = kind;
        IsOnline = online;
        _query = new BackgroundQuery(services.Hub, "the title", NoteLoadFailed, services.Capabilities);
        _previewQuery = new BackgroundQuery(services.Hub, "the files to delete");
        _relocateQuery = new BackgroundQuery(services.Hub, "the fixed match");
        _player = new Lazy<string?>(services.PlayerName);
        _players = new Lazy<IReadOnlyList<PlayerChoice>>(services.Players);
        Header = new EditableItem(null, TargetKind.Title, titleId, "", false);
        PlayText = PlayLabel = "Play";
        ShowsEpisodeFrames = services.ShowEpisodeFrames();
        Facts = new TitleFactsBlock(navigation.OpenBrowse, services.People, (site, url) => _ = services.OpenSite(Header.Name, site, url))
        {
            ShowEpisodes = services.ShowCastEpisodeCount(),
        };
        Similar = new SimilarTitlesViewModel(titleId, services, navigation);
    }

    /// <summary>The genres, facts and cast under the description.</summary>
    public TitleFactsBlock Facts { get; }

    /// <summary>The library titles like this one, at the foot of the page. Always empty for an online title.</summary>
    public SimilarTitlesViewModel Similar { get; }

    /// <summary>
    /// What the list under the graph shows, flat so it virtualizes: the episodes of <see cref="ListedSeason"/>, then
    /// <see cref="FilesHeader"/> and the loose files, then the extras under a header of their own. A refresh changes it row
    /// by row.
    /// </summary>
    public ObservableCollection<object> Rows { get; } = [];

    /// <summary>The height of a row in a show's list at 100% size. <see cref="Sizing.UiSizes"/> holds what it is drawn at.</summary>
    public const double RowHeight = 96;

    /// <summary>The same for the files of a movie that has several, and for extras.</summary>
    public const double FileRowHeight = 56;

    /// <summary>The height of the "Other files" and "Extras" heading rows at 100% size.</summary>
    public const double FilesHeaderHeight = 48;

    /// <summary>
    /// What the list adds up to at 100% size. Every row has a known height, so the list is given its full height at once: the scroll
    /// bar is right from the first frame, and it does not jump when the list first scrolls into view.
    /// </summary>
    [ObservableProperty]
    public partial double ListHeight { get; private set; }

    /// <summary>The season whose episodes are listed. The viewer picks it in the graph or with the arrows on its header.</summary>
    [ObservableProperty]
    public partial SeasonItem? ListedSeason { get; private set; }

    /// <summary>A page for a TMDB title that is not in the library (an online search hit).</summary>
    public static TitleViewModel Online(int tmdbId, TitleKind kind, TitleServices services, TitleNavigation navigation) =>
        new(0, tmdbId, kind, online: true, services, navigation);

    public bool IsOnline { get; }

    public bool IsLibrary => !IsOnline;

    // ---- Refresh and when the data last came from the source ----

    private int? _refreshTmdbId;
    private TitleKind _refreshKind;
    private bool _checkedOnOpen;
    private ITimer? _tick;

    /// <summary>
    /// The page was opened from the search palette: the first load asks the source whether the title changed (a show may
    /// have been renewed) instead of the daily check.
    /// </summary>
    public bool ConfirmOnOpen { get; init; }

    /// <summary>When the title's data last came from the source. Null if it never did.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatedText), nameof(UpdatedTooltip))]
    public partial DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>The page has a TMDB title to say something about. A title known only by its file name has not.</summary>
    public bool ShowUpdated => _refreshTmdbId is not null;

    /// <summary>The Refresh button shows: the title has a TMDB id and this PC may refresh (a viewer's may not).</summary>
    public bool CanRefresh => _refreshTmdbId is not null && _s.Search.CanRefresh;

    public string RefreshText => "Refresh";

    public string UpdatedText => UpdatedAt is { } at ? "Updated " + RelativeTime.Format(at, _s.Time.GetUtcNow()) : "Not updated yet";

    public string? UpdatedTooltip => UpdatedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Why the last Refresh changed nothing, in a few words. Null when it worked or was not pressed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefreshNote))]
    public partial string? RefreshNote { get; private set; }

    public bool HasRefreshNote => RefreshNote is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshNowCommand))]
    public partial bool IsRefreshing { get; private set; }

    private bool CanRefreshNow => !IsRefreshing;

    [RelayCommand(CanExecute = nameof(CanRefreshNow))]
    private async Task RefreshNowAsync()
    {
        if (_refreshTmdbId is not { } tmdbId) return;

        IsRefreshing = true;
        RefreshNote = null;
        try
        {
            var outcome = await _s.Search.RefreshTitleAsync(tmdbId, _refreshKind, CancellationToken.None);
            RefreshNote = NoteOf(outcome);
            if (outcome.State != RefreshState.Updated) return;

            if (IsOnline)
            {
                _onlineLook = null; // the page asks the source for the title again
                Graph?.Stop();
            }

            _specialsAsked = false;
            await RefreshAfterMetadataChangeAsync();
        }
        catch (Exception e)
        {
            RefreshNote = "Refresh failed";
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't refresh {Header.Name}.", e.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private string? NoteOf(RefreshOutcome outcome) => outcome.State switch
    {
        RefreshState.Cooldown => outcome.RetryAt is { } at
            ? string.Create(CultureInfo.InvariantCulture, $"Try again in {Math.Max(1, (int)Math.Ceiling((at - _s.Time.GetUtcNow()).TotalSeconds))} s")
            : "Try again in a minute",
        RefreshState.Offline => "Offline",
        RefreshState.Limited => ProblemNote(outcome, UnavailableReason.RateLimited),
        RefreshState.NoKey => ProblemNote(outcome, UnavailableReason.NoKey),
        RefreshState.KeyRejected => ProblemNote(outcome, UnavailableReason.KeyRejected),
        RefreshState.Failed => ProblemNote(outcome, UnavailableReason.ServerError),
        _ => null,
    };

    private string ProblemNote(RefreshOutcome outcome, UnavailableReason reason) =>
        ProblemText.Line(outcome.Problem ?? new MetadataProblem(reason, RetryAt: outcome.RetryAt), _s.Time);

    // What a library page does the first time it has loaded: the daily check of an ongoing show, or, when the page was
    // opened from search, a fresh look at the title. A show also gets the seasons it has no episodes of, so it need not
    // wait for the background pass. A viewer's page does none of it, and nothing is said when it is skipped.
    private async Task CheckOnOpenAsync(int tmdbId, TitleKind kind)
    {
        try
        {
            var outcome = ConfirmOnOpen
                ? await _s.Search.ConfirmTitleAsync(tmdbId, kind, CancellationToken.None)
                : await _s.Search.RefreshIfDueAsync(tmdbId, kind, CancellationToken.None);
            var filled = kind == TitleKind.Show && _s.FillSeasons is { } fill && await fill(_titleId, tmdbId);
            if (outcome.State == RefreshState.Updated || filled) await RefreshAfterMetadataChangeAsync();
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't check the title for changes: {e.Message}");
        }
    }

    private (int TmdbId, TitleKind Kind, TitleFields Fields)? _castAsked;
    private (int TmdbId, TitleKind Kind)? _castOf; // the title whose details are shown, also while they are read again
    private Task _cast = Task.CompletedTask;
    private Task _poster = Task.CompletedTask;
    private Task _similar = Task.CompletedTask;

    /// <summary>
    /// The page's load with the cast, the poster's file and the row of similar titles it asks for. A title seen before has
    /// them at hand, so its page is drawn with them.
    /// </summary>
    internal async Task OpenAsync()
    {
        if (await OpensArchivedAsync()) return;

        await RefreshAsync();
        await Task.WhenAll(_cast, _poster, _similar);
    }

    // The whole cast and the other facts, once per title and set of fields shown: a title stored before they were kept
    // costs one request the first time.
    private void LoadCast(int? tmdbId, TitleKind kind)
    {
        if (tmdbId is not { } id || _castAsked == (id, kind, Facts.Fields)) return;

        if (_castOf != (id, kind)) ShowImdbId(null);
        _castAsked = (id, kind, Facts.Fields);
        _castOf = (id, kind);
        _cast = LoadCastAsync(id, kind);
    }

    private async Task LoadCastAsync(int tmdbId, TitleKind kind)
    {
        try
        {
            var answer = await _s.Search.GetDetailsWithCastAsync(tmdbId, kind, CancellationToken.None);
            if (_closed || _castOf != (tmdbId, kind)) return;

            Facts.ShowDetails(tmdbId, kind, answer.Value);
            ShowImdbId(answer.Value?.ImdbId);
            Graph?.SetSeasonNames(answer.Value?.SeasonNames);
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't load the cast: {e.Message}");
        }
    }

    private async Task RefreshAfterMetadataChangeAsync()
    {
        var previous = Graph;
        _castAsked = null; // the cast and the other facts may have changed too
        await RefreshAsync();
        if (!_closed && _graphCanLoad && Graph is { } graph && ReferenceEquals(previous, graph))
            await graph.ReloadAsync();
    }

    // The page now knows which TMDB title it shows and when its data came from the source.
    private void ShowFreshness(int? tmdbId, TitleKind kind, DateTimeOffset? updatedAt)
    {
        _refreshTmdbId = tmdbId;
        _refreshKind = kind;
        UpdatedAt = updatedAt;
        OnPropertyChanged(nameof(ShowUpdated));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanCheckEpisodes));
        OnPropertyChanged(nameof(UpdatedText));
        StartTicking();
        _ = SyncWatchlistAsync();
    }

    // "Updated 5 min ago" keeps counting while the page is open. A load that lands after the page was left starts
    // nothing: Closed has run and would not stop the timer, which would then hold the page for the app's lifetime.
    private void StartTicking()
    {
        if (_tick is not null || _closed) return;

        _tick = _s.Time.CreateTimer(_ => Tick(), null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
    }

    private void Tick()
    {
        if (_tick is null) return;

        void Raise()
        {
            OnPropertyChanged(nameof(UpdatedText));
            _tick?.Change(TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        }

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Raise();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Raise);
    }

    /// <summary>False for a viewer: Rename, Hide, Fix match, Not a movie or show and Delete belong to the owner's PC.</summary>
    public bool CanEdit => _s.Owner is not null;

    /// <summary>The name, with its inline rename and hide.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHiddenTag))]
    public partial EditableItem Header { get; private set; }

    public bool ShowHiddenTag => IsLibrary && Header.IsHidden;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions), nameof(ShowDetails))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>The title is no longer in the library (everything was deleted, or the folder left).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions), nameof(ShowDetails))]
    public partial bool NotFound { get; private set; }

    public string NotFoundText => "This title isn't in the library anymore.";

    /// <summary>"Not in library" (online), "Not identified (offline)", or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTag))]
    public partial string? Tag { get; private set; }

    public bool HasTag => Tag is not null;

    [ObservableProperty]
    public partial string? YearText { get; private set; }

    /// <summary>A movie's length under the year, "1 h 35 min". Null for a show or while unknown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLengthText))]
    public partial string? LengthText { get; private set; }

    public bool HasLengthText => LengthText is not null;

    /// <summary>"★ 8.4": the rating shown first.</summary>
    [ObservableProperty]
    public partial string? RatingText { get; private set; }

    /// <summary>Every rating the title has, the one shown first leading, each with its source.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatingLinks))]
    public partial IReadOnlyList<RatingPick> Ratings { get; private set; } = [];

    /// <summary><see cref="Ratings"/>, each opening the title's page on its site.</summary>
    public IReadOnlyList<RatingLink> RatingLinks => Ratings.Select(LinkOf).ToList();

    // The title's IMDb id, which arrives with the cast.
    private string? _imdbId;

    private RatingLink LinkOf(RatingPick rating)
    {
        var url = _castOf is { } title ? ProviderLinks.Title(rating.Source, title.Kind, title.TmdbId, _imdbId) : null;
        return new(rating, url is null ? null : new AsyncRelayCommand(() => _s.OpenSite(Header.Name, ProviderLinks.Name(rating.Source), url)));
    }

    private void ShowImdbId(string? imdbId)
    {
        _imdbId = imdbId;
        OnPropertyChanged(nameof(RatingLinks));
    }

    [ObservableProperty]
    public partial string? Overview { get; private set; }

    /// <summary>The poster file in the image cache, once found.</summary>
    [ObservableProperty]
    public partial string? PosterLocalPath { get; private set; }

    /// <summary>An online title the source gave no details for: "Offline", "TMDB request limit reached", or what else it was.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOfflineMessage), nameof(ShowDetails))]
    public partial string? OfflineMessage { get; private set; }

    /// <summary>Under <see cref="OfflineMessage"/>: what ends it, "Try again at 14:32.". Null when there is nothing to do.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOfflineAdvice))]
    public partial string? OfflineAdvice { get; private set; }

    public bool HasOfflineAdvice => OfflineAdvice is not null;

    public bool HasOfflineMessage => OfflineMessage is not null;

    /// <summary>The Play, edit and delete buttons: library titles only.</summary>
    public bool ShowActions => IsLibrary && IsLoaded && !NotFound;

    public bool ShowDetails => IsLoaded && !NotFound && !HasOfflineMessage;

    /// <summary>What Play does in full, "Resume S01E04 from 00:23:10": the button's tooltip.</summary>
    [ObservableProperty]
    public partial string PlayText { get; private set; }

    /// <summary>The text on the button: <see cref="PlayText"/> without the time, which the bar under it shows.</summary>
    [ObservableProperty]
    public partial string PlayLabel { get; private set; }

    /// <summary>The progress of what Resume starts, 0 to 1, drawn as a bar under <see cref="PlayText"/>; 0 for Play.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlayProgress))]
    public partial double PlayProgress { get; private set; }

    public bool HasPlayProgress => PlayProgress > 0;

    /// <summary>The Play button works: a file can start, or there is no player and the button opens Settings.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    public partial bool CanPlay { get; private set; }

    /// <summary>Why nothing can play ("File missing"), shown beside the button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlayReason))]
    public partial string? PlayReason { get; private set; }

    public bool HasPlayReason => PlayReason is not null;

    [ObservableProperty]
    public partial IReadOnlyList<SeasonItem> Seasons { get; private set; } = [];

    /// <summary>Files that belong to no episode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFiles))]
    public partial IReadOnlyList<EpisodeItem> Files { get; private set; } = [];

    /// <summary>A movie's only file is the movie itself. List files for shows and for several versions.</summary>
    public bool ShowFiles => Files.Count > 1 || (Files.Count == 1 && _kind == TitleKind.Show);

    private IReadOnlyList<ExtraItem> _extras = [];

    public bool HasSeasons => Seasons.Count > 0;

    public string HideText => Header.HideText;

    /// <summary>A show's button sets or clears the show's own mark. A movie's marks its files, and its mark with them.</summary>
    public string WatchedText => IsWatched ? "Mark unwatched" : "Mark watched";

    public bool IsWatched => _kind == TitleKind.Show ? _showMarked : _movieWatched;

    /// <summary>The library keeps a watched mark for every title it has, with files or without.</summary>
    public bool CanMarkWatched => !IsOnline;

    /// <summary>"Remove from library" shows: every file is missing from a folder that could be read, and this PC may edit.</summary>
    [ObservableProperty]
    public partial bool ShowRemoveMissing { get; private set; }

    partial void OnShowRemoveMissingChanged(bool value) => RaiseMenuSeparatorsChanged();

    /// <summary>The show has an episode that isn't watched, so "Mark every episode watched" would change something.</summary>
    public bool CanMarkEpisodesWatched => _kind == TitleKind.Show && _files.Any(f => !f.Watched);

    public bool CanMarkEpisodesUnwatched => _kind == TitleKind.Show && _files.Any(f => f.Watched);

    /// <summary>The title has files on this PC for File Explorer to show.</summary>
    public bool CanReveal => _s.FilesHere && _files.Count > 0;

    /// <summary>Something of the title is watched or started.</summary>
    public bool CanResetProgress => _anyProgress;

    /// <summary>The "⋯" menu has something in it: the owner's edits, or the entries a viewer may use too.</summary>
    public bool ShowMore => CanEdit || CanReveal || CanMarkEpisodesWatched || CanMarkEpisodesUnwatched || CanResetProgress || CanChooseTracks;

    // The "⋯" menu in five groups, most used first, a line between two that both show: audio and subtitles, watched
    // state, edits, the file, and what hides or removes the title. Edits come with the remove group (both need CanEdit).
    private bool HasWatchedGroup => CanMarkEpisodesWatched || CanMarkEpisodesUnwatched || CanResetProgress;

    private bool HasFileGroup => CanShowMediaInfo || CanReveal;

    private bool HasRemoveGroup => CanEdit || ShowRemoveMissing;

    public bool ShowTracksSeparator => CanChooseTracks && (HasWatchedGroup || HasFileGroup || HasRemoveGroup);

    public bool ShowWatchedSeparator => HasWatchedGroup && (HasFileGroup || HasRemoveGroup);

    public bool ShowEditSeparator => CanEdit;

    public bool ShowFileSeparator => HasFileGroup && HasRemoveGroup;

    /// <summary>A short message under the buttons ("Connect to the internet to fix this match").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    public bool HasNotice => Notice is not null;

    /// <summary>What the last "Delete from disk" did, one line each.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeleteSummary))]
    public partial IReadOnlyList<string> DeleteSummary { get; private set; } = [];

    public bool HasDeleteSummary => DeleteSummary.Count > 0;

    // ---- Loading ----

    public override Task RefreshAsync() => IsOnline ? RefreshOnlineAsync() : RefreshLibraryAsync();

    private Task RefreshLibraryAsync() => _query.RunAsync(
        () =>
        {
            var details = _s.Library.Title(_titleId);
            var next = details is null ? null : _s.Library.NextEpisodeFileId(_titleId);
            return new Loaded(details, next, _player.Value, _players.Value); // the players are looked up once per page
        },
        loaded =>
        {
            Apply(loaded);
            _similar = Similar.RefreshAsync(); // after the page, so a library that can't be read is reported once
        });

    private Task RefreshOnlineAsync()
    {
        // The library changing says nothing new about a TMDB title. Whether it is on the watchlist may have.
        if (_onlineLook == (_s.VisibleRatings, _s.LeadRating(), _s.PageFields(_kind)))
        {
            if (Graph is { } graph) FollowRatings(graph);
            return SyncWatchlistAsync();
        }

        return _query.RunAsync(
            ct => _s.Search.GetOnlineDetailsAsync(_tmdbId, _onlineKind, ct),
            ApplyOnline);
    }

    /// <summary>Asks the source for the online title again, after <see cref="OfflineMessage"/> said it gave none.</summary>
    [RelayCommand]
    private Task RetryOnlineAsync() => RefreshOnlineAsync();

    private sealed record Loaded(TitleDetailsView? Details, int? NextFileId, string? Player, IReadOnlyList<PlayerChoice> Players);

    private void Apply(Loaded data)
    {
        _playerName = data.Player;
        Players = data.Players;
        _playerKnown = true;
        IsLoaded = true;

        if (data.Details is not { } d)
        {
            NotFound = true;
            _files = [];
            _playFileId = null;
            Seasons = [];
            Files = [];
            _extras = [];
            _items = [];
            _selected = null;
            ListedSeason = null;
            _nextItem = null;
            Graph = null;
            Rows.Clear();
            ListHeight = 0;
            CanPlay = false;
            PlayProgress = 0;
            LengthText = null;
            RaisePlaybackActionsChanged();
            PlayReason = null;
            ShowRemoveMissing = false;
            _showMarked = false;
            _movieWatched = false;
            _anyProgress = false;
            ShowArchive(null);
            RaiseWatchedChanged();
            return;
        }

        NotFound = false;
        _kind = d.Kind;
        _showMarked = d.ShowMarkedWatched;
        _movieWatched = d.Kind == TitleKind.Movie && d.Watched;
        _pickedByHand = d.PickedByHand;
        ShowRemoveMissing = CanEdit && d.CanRemoveMissing && d.Archive is null;

        Tag = d.Offline ? NotIdentified.Label(_pickedByHand ? null : _s.Hub.Current.IdentificationPause) : null;
        YearText = YearOf(d.Year, d.EndYear);
        Facts.Fields = _s.PageFields(d.Kind);
        LengthText = Shown(TitleFields.Runtime) ? LengthOf(d.Kind, d.RuntimeMin) ?? EpisodeLengthOf(d.Kind, d.Facts) : null;
        ShowRatings(d.Rating, d.RatingFrom, d.TmdbRating, d.ImdbRating, d.TmdbVotes, d.ImdbVotes);
        Overview = Shown(TitleFields.Description) ? d.Overview : null;
        Facts.ShowFacts(d.Offline ? null : d.TmdbId, d.Kind, d.Facts);
        if (!d.Offline) LoadCast(d.TmdbId, d.Kind);
        ShowPoster(d.PosterPath);
        ShowFreshness(d.Offline ? null : d.TmdbId, d.Kind, d.UpdatedAt);

        // Items the page already has are updated in place: the list keeps their elements, so a name being typed or
        // the button the viewer has focused is still there after the refresh.
        if (_headerLoaded)
        {
            Header.Update(d.Name, d.Hidden);
            OnPropertyChanged(nameof(ShowHiddenTag));
        }
        else
        {
            Header = new EditableItem(this, TargetKind.Title, d.TitleId, d.Name, d.Hidden);
            _headerLoaded = true;
        }

        var known = _items;
        var next = new Dictionary<(TargetKind, int), EditableItem>();
        var seasons = d.Seasons.Select(season =>
        {
            var episodes = season.Episodes
                .Select(e =>
                {
                    var item = Reuse(known, next, (TargetKind.Episode, e.EpisodeId), i => i.Refresh(e), () => EpisodeItem.Of(this, e));
                    item.Parts = (e.Parts ?? [])
                        .Select(p => Reuse(known, next, (TargetKind.File, p.FileId), i => i.Refresh(p), () => EpisodeItem.Of(this, p)))
                        .ToList();
                    return item;
                })
                .ToList();
            return Reuse(known, next, (TargetKind.Season, season.Id), i => i.Refresh(season, episodes), () => new SeasonItem(this, season, episodes));
        }).ToList();
        var files = d.Files
            .Select(f => Reuse(known, next, (TargetKind.File, f.FileId), i => i.Refresh(f), () => EpisodeItem.Of(this, f)))
            .ToList();
        _items = next;
        Seasons = seasons;
        Files = files;
        _extras = (d.Extras ?? []).Select(e => _extras.FirstOrDefault(i => i.Extra == e) ?? new ExtraItem(this, e)).ToList();
        OnPropertyChanged(nameof(HasSeasons));
        OnPropertyChanged(nameof(ShowFiles));

        var rows = seasons.SelectMany(s => s.Episodes).SelectMany(e => e.Parts.Prepend(e)).Concat(files).Where(i => i.FileId is not null).ToList();
        _files = rows.GroupBy(i => i.FileId!.Value).Select(g => (g.Key, g.Any(i => i.IsWatched))).ToList();
        // Episodes with no file count too: their marks outlive the files.
        _anyProgress = _showMarked || _movieWatched
            || seasons.SelectMany(s => s.Episodes).SelectMany(e => e.Parts.Prepend(e)).Concat(files).Any(i => i.IsWatched || i.PositionS > 0);
        OnPropertyChanged(nameof(HideText));
        ShowArchive(d.Archive);
        if (!HasFile && d.Archive is null) Tag = NotInLibraryTag; // only a collection keeps it
        RaiseWatchedChanged();

        ApplyPlay(d, data.NextFileId, rows);
        Select(seasons, data.NextFileId);
        UpdateGraph(d);
        SyncRows(files);

        // Last, because a reload it starts can finish at once, and what is shown after that would be the older data.
        if (!_checkedOnOpen && _refreshTmdbId is { } checkId && _s.Search.CanRefresh)
        {
            _checkedOnOpen = true;
            _ = CheckOnOpenAsync(checkId, d.Kind);
        }
    }

    private void RaiseWatchedChanged()
    {
        OnPropertyChanged(nameof(IsWatched));
        OnPropertyChanged(nameof(WatchedText));
        OnPropertyChanged(nameof(CanMarkEpisodesWatched));
        OnPropertyChanged(nameof(CanMarkEpisodesUnwatched));
        OnPropertyChanged(nameof(CanResetProgress));
        OnPropertyChanged(nameof(CanReveal));
        OnPropertyChanged(nameof(ShowMore));
        RaiseMenuSeparatorsChanged();
    }

    private void RaiseMenuSeparatorsChanged()
    {
        OnPropertyChanged(nameof(ShowTracksSeparator));
        OnPropertyChanged(nameof(ShowWatchedSeparator));
        OnPropertyChanged(nameof(ShowFileSeparator));
    }

    // The season the page lists: the one the viewer picked, else the one holding the episode Play starts, else the first
    // that has a file, else the first.
    private void Select(IReadOnlyList<SeasonItem> seasons, int? nextFileId)
    {
        _selected = seasons.FirstOrDefault(s => s.Number == _chosenSeason)
            ?? seasons.FirstOrDefault(s => nextFileId is not null && s.Episodes.Any(e => e.FileId == nextFileId))
            ?? seasons.FirstOrDefault(s => s.Episodes.Any(e => e.FileId is not null))
            ?? seasons.FirstOrDefault();
    }

    // A show gets the episode graph above its list. It is told the library again after every change, so a watched
    // episode changes colour at once.
    private void UpdateGraph(TitleDetailsView d)
    {
        if (d.Kind != TitleKind.Show || d.Seasons.All(s => s.Number <= 0 || s.Episodes.Count == 0))
        {
            Graph = null;
            return;
        }

        var identity = d.Offline ? 0 : d.TmdbId ?? 0;
        var numbers = d.Seasons.Select(s => s.Number);
        var ratings = _s.VisibleRatings;
        var lead = _s.LeadRating();
        var graph = Graph;
        var replaced = graph is null || !graph.Matches(identity, numbers, ratings, lead);
        if (replaced)
        {
            graph = new EpisodeGraphViewModel(
                identity, numbers, _s.Search, _s.Posters.LoadStillAsync, library: true,
                ratings: ratings, hub: _s.Hub, showName: d.Name)
            {
                Mode = identity != 0 && ratings.ShowsAnySource ? graph?.Mode ?? GraphMode.Progress : GraphMode.Progress,
                EpisodeMenu = (season, episode) => EpisodeAt(season, episode)?.PlaybackMenu() ?? [],
                EpisodeFileMenu = (season, episode) => EpisodeAt(season, episode)?.FileMenu() ?? [],
                LibraryTitleId = _titleId,
                RatingEdits = _s.EpisodeRatings,
                AskRating = _s.Dialogs.AskName,
                LeadRating = lead,
                OpenRatingGuide = _nav.OpenRatingGuide,
                Source = _s.Ratings?.Grid ?? GridRatings.Auto,
                Sources = _s.Ratings?.Sources ?? GridSources.All,
                DataRevision = _s.Ratings?.DataRevision ?? 0,
                OpenSourceSettings = _nav.OpenRatingSources,
                SaveSource = SaveGridSource,
            };
            Graph = graph;
        }

        _graphCanLoad = identity != 0;
        graph!.SetLibrary(d.Seasons.Select(s => new LibrarySeason(s.Number, s.Episodes.Select(LibraryEpisodeOf).ToList())).ToList());
        if (!replaced) FollowRatings(graph);
        graph.SelectedSeason = _selected?.Number;
        if (replaced && _graphCanLoad && !_closed) _ = graph.LoadAsync();
    }

    private static LibraryEpisode LibraryEpisodeOf(EpisodeRow e)
    {
        var (state, status) = e.FileId is null ? e.Watched ? (EpisodeState.WatchedNoFile, "Watched · No file") : (EpisodeState.NoFile, "No file")
            : e.Missing ? (EpisodeState.Missing, "File missing")
            : e.Watched ? (EpisodeState.Watched, "Watched")
            : e.PositionS > 0 ? (EpisodeState.Started, $"Stopped at {TimeText.Format(e.PositionS)}")
            : (EpisodeState.Unwatched, "Unwatched");
        var progress = state == EpisodeState.Started && e.DurationS > 0 ? Math.Clamp(e.PositionS / e.DurationS, 0, 1) : 0;
        return new LibraryEpisode(e.Number, e.Name, e.AirDate, e.RuntimeMin, e.Hidden, state, progress, status);
    }

    /// <summary>Raised when the viewer pressed an episode in the graph: the list should bring that row into view.</summary>
    public event Action<EpisodeItem>? ScrollRequested;

    private void OnGraphChosen(int season, int? episode)
    {
        if (Seasons.FirstOrDefault(s => s.Number == season) is not { } target) return;

        Choose(target);
        if (episode is { } number && target.Episodes.FirstOrDefault(e => e.Number == number) is { } item) ScrollRequested?.Invoke(item);
    }

    private EpisodeItem? EpisodeAt(int season, int episode) =>
        Seasons.FirstOrDefault(s => s.Number == season)?.Episodes.FirstOrDefault(e => e.Number == episode);

    /// <summary>The poster's right-click menu: look at it and save it, and Change poster for a library title this app can edit.</summary>
    public IReadOnlyList<MenuEntry> PosterMenu()
    {
        if (!ShowDetails) return [];

        var entries = new List<MenuEntry>();
        if (_posterPath is { } path)
        {
            entries.Add(new MenuEntry("View full size", () => _s.Dialogs.ViewPoster(new PosterPicture(
                PosterLocalPath, ct => _s.Posters.LoadOriginalAsync(path, ct), () => SavePosterAsync(path)))));
            entries.Add(new MenuEntry("Save poster", async () =>
            {
                if (await SavePosterAsync(path) is { } problem) await _s.Dialogs.Message(problem);
            }));
        }

        if (IsLibrary && CanEdit) entries.Add(new MenuEntry("Change poster", ChangePosterAsync));
        return entries;
    }

    // What went wrong, or null when the poster was saved or the viewer cancelled.
    private async Task<string?> SavePosterAsync(string path)
    {
        var name = YearText is { } year ? $"{Header.Name} ({year})" : Header.Name;
        if (await _s.Posters.LoadOriginalAsync(path, CancellationToken.None) is not { } file) return PosterPicture.NotLoaded;

        var plain = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        if (await _s.Dialogs.PickSavePicture(plain + Path.GetExtension(file)) is not { } target) return null;

        try
        {
            await Task.Run(() => File.Copy(file, target, overwrite: true));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't save the poster: {e.Message}";
        }
    }

    private async Task ChangePosterAsync()
    {
        if (await _s.ChangePosterAsync(_titleId, Header.Name)) await RefreshAsync();
    }

    internal bool ShowsLibraryTitle(int titleId) => !IsOnline && _titleId == titleId;

    internal bool ShowsOnlineTitle(int tmdbId, TitleKind kind) => IsOnline && _tmdbId == tmdbId && _onlineKind == kind;

    /// <summary>The season before (-1) or after (1) the listed one.</summary>
    internal void StepSeason(int step)
    {
        var at = _selected is null ? -1 : Seasons.ToList().IndexOf(_selected);
        if (at >= 0 && at + step >= 0 && at + step < Seasons.Count) Choose(Seasons[at + step]);
    }

    private void Choose(SeasonItem season)
    {
        _chosenSeason = season.Number;
        _selected = season;
        if (Graph is not null) Graph.SelectedSeason = season.Number;
        SyncRows(Files);
    }

    private void ApplyPlay(TitleDetailsView d, int? next, List<EpisodeItem> rows)
    {
        var item = next is null ? null : rows.FirstOrDefault(i => i.FileId == next);
        _playFileId = next is not null && item?.Missing != true ? next : null;
        if (_nextItem is not null && !ReferenceEquals(_nextItem, item)) _nextItem.IsNext = false;
        _nextItem = item;
        if (item is not null) item.IsNext = true;

        var code = item?.Code is { } c ? c + " " : "";
        var started = _playerName is not null && item is { IsWatched: false, PositionS: > 0 } ? item : null;
        PlayText = _playerName is null ? "Choose a player"
            : started is not null ? $"Resume {code}from {TimeText.Clock(started.PositionS)}"
            : $"Play {code}".TrimEnd();
        PlayLabel = started is not null ? $"Resume {code}".TrimEnd() : PlayText;
        PlayProgress = started?.Progress ?? 0;
        PlayReason = _playFileId is not null || !ShowPlay ? null
            : next is null && !d.Missing ? "Nothing to play"
            : FailureText.FileMissing;
        CanPlay = _playerName is null || _playFileId is not null;
        RaisePlaybackActionsChanged();
    }

    private void ApplyOnline(OnlineAnswer<TitleDetails> answer)
    {
        IsLoaded = true;
        Tag = NotInLibraryTag;
        if (answer.Value is not { } details)
        {
            // An answer with no reason is a viewer's server turning the request down.
            var problem = answer.Problem ?? new MetadataProblem(UnavailableReason.ServerError);
            OfflineMessage = ProblemText.Title(problem);
            OfflineAdvice = problem.Reason == UnavailableReason.Offline
                ? "Connect to the internet to load details."
                : ProblemText.Advice(problem, _s.Time, ownKeys: _s.Capabilities.Connection is null);
            return;
        }

        _kind = details.Kind;
        Facts.Fields = _s.PageFields(_kind);
        _onlineLook = (_s.VisibleRatings, _s.LeadRating(), Facts.Fields);
        OfflineMessage = null;
        OfflineAdvice = null;
        Header = new EditableItem(null, TargetKind.Title, 0, details.Name, false);
        YearText = YearOf(details.Year, details.EndYear);
        LengthText = Shown(TitleFields.Runtime) ? LengthOf(details.Kind, details.RuntimeMin) ?? EpisodeLengthOf(details.Kind, details.Facts) : null;
        ShowRatings(details.Rating, details.RatingFrom, details.TmdbValue, details.ImdbRating, details.TmdbVotes, details.ImdbVotes);
        Overview = Shown(TitleFields.Description) ? details.Overview : null;
        Facts.ShowFacts(_tmdbId, details.Kind, details.Facts);
        Facts.ShowDetails(_tmdbId, details.Kind, details);
        _castAsked = null;
        if (LacksSomething(details)) LoadCast(_tmdbId, details.Kind);
        else _castOf = (_tmdbId, details.Kind);

        if (details.ImdbId is { } imdbId) ShowImdbId(imdbId);
        ShowPoster(details.PosterPath);
        ShowFreshness(_tmdbId, details.Kind, details.FetchedAt);
        ShowGraph(details);
    }

    // A title kept from before some of this was collected, or from before a source with a field the page shows was on.
    private bool LacksSomething(TitleDetails details) =>
        details.Cast is null || details.Extras is null || details.PredatesProducers
        || (details.Kind == TitleKind.Show && details.SeasonNames is null && details.AnsweredBy(TitleSource.Tmdb))
        || (Facts.Fields & ~details.Covered) != TitleFields.None;

    // A show not in the library gets the episode graph under its header. The seasons load in the background.
    private void ShowGraph(TitleDetails details)
    {
        Graph = null;
        if (details.Kind != TitleKind.Show || details.SeasonNumbers.All(n => n <= 0)) return;
        if (!_s.VisibleRatings.ShowsAnySource) return; // this graph holds nothing but ratings

        Graph = new EpisodeGraphViewModel(
            _tmdbId, details.SeasonNumbers, _s.Search, _s.Posters.LoadStillAsync, ratings: _s.VisibleRatings, hub: _s.Hub,
            showName: details.Name, seasonNames: details.SeasonNames)
        {
            RatingEdits = _s.EpisodeRatings,
            AskRating = _s.Dialogs.AskName,
            LeadRating = _s.LeadRating(),
            OpenRatingGuide = _nav.OpenRatingGuide,
            ShowImdbId = details.ImdbId,
            Source = _s.Ratings?.Grid ?? GridRatings.Auto,
            Sources = _s.Ratings?.Sources ?? GridSources.All,
            DataRevision = _s.Ratings?.DataRevision ?? 0,
            OpenSourceSettings = _nav.OpenRatingSources,
            SaveSource = SaveGridSource,
        };
        if (!_closed) _ = Graph.LoadAsync();
    }

    // The source picked on the graph, the keys and the IMDb pack set up since, and stored ratings that changed.
    private void FollowRatings(EpisodeGraphViewModel graph)
    {
        if (_s.Ratings is { } ratings) graph.Follow(ratings.Sources, ratings.Grid, ratings.DataRevision);
    }

    private void SaveGridSource(GridRatings source)
    {
        if (_s.Ratings?.SaveGrid(source) == false)
            _s.Hub.Log(ActivityLevel.Warning, "Couldn't save the episode graph's rating source.", "Close any program that has settings.json open.");
    }

    /// <summary>The episode graph of a show: ratings for one that is not in the library, progress for one that is. Null for a movie.</summary>
    [ObservableProperty]
    public partial EpisodeGraphViewModel? Graph { get; private set; }

    partial void OnGraphChanged(EpisodeGraphViewModel? oldValue, EpisodeGraphViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.Stop();
            oldValue.Chosen -= OnGraphChosen;
            oldValue.PropertyChanged -= OnGraphPropertyChanged;
        }

        if (newValue is { IsLibrary: true })
        {
            newValue.Chosen += OnGraphChosen;
            newValue.PropertyChanged += OnGraphPropertyChanged;
        }
    }

    private void OnGraphPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EpisodeGraphViewModel.Seasons) or nameof(EpisodeGraphViewModel.IsLoading) && _selected is { } season)
            SetRowDetails(season);
    }

    // What the sources say about the season's episodes: ratings, descriptions and stills. The graph has them, except
    // for the specials, which it leaves out.
    private void SetRowDetails(SeasonItem season)
    {
        SetRowRatings(season);

        var specials = season.Number == 0;
        if (specials && _graphCanLoad && !_specialsAsked) _ = LoadSpecialsAsync();
        var known = specials
            ? _specials?.Select(e => (e.Number, e.Overview, e.StillPath))
            : Graph?.Seasons.FirstOrDefault(s => s.Number == season.Number)?.Episodes.Select(e => (e.Number, e.Overview, e.StillPath));
        var details = (known ?? []).GroupBy(e => e.Number).ToDictionary(g => g.Key, g => g.First());
        var settled = !_graphCanLoad || (specials ? _specials is not null : Graph?.IsLoading != true);
        foreach (var item in season.Episodes)
        {
            var (_, overview, still) = details.GetValueOrDefault(item.Number);
            item.SetDetails(overview, still, settled);
            foreach (var part in item.Parts) part.SetDetails(null, null, settled: true);
        }
    }

    private bool _specialsAsked;
    private IReadOnlyList<EpisodeDetails>? _specials; // null until the source answered

    // Once, the first time the specials are listed, and again after a refresh.
    private async Task LoadSpecialsAsync()
    {
        if (_refreshTmdbId is not { } tmdbId) return;

        _specialsAsked = true;
        IReadOnlyList<EpisodeDetails> found = [];
        try
        {
            found = (await _s.Search.GetOnlineSeasonAsync(tmdbId, 0, CancellationToken.None)).Value?.Episodes ?? [];
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't load the specials: {e.Message}");
        }

        _specials = found;
        if (_selected is { Number: 0 } season) SetRowDetails(season);
    }

    /// <summary>The list holds a movie's several files, and no episodes.</summary>
    internal bool ListsMovieFiles => _kind == TitleKind.Movie;

    /// <summary>The rows of a show keep a place for each episode's picture.</summary>
    internal bool ShowsEpisodeFrames { get; private set; }

    internal DateTimeOffset Now => _s.Time.GetUtcNow();

    internal Task<string?> LoadStillAsync(string path, CancellationToken ct) => _s.Posters.LoadStillAsync(path, ct);

    internal Task<string?> FrameOfFileAsync(int fileId, CancellationToken ct) => _s.FrameOfFileAsync(fileId, ct);

    // The season's rows get their ratings from the graph, which has them with the edits applied.
    private void SetRowRatings(SeasonItem season)
    {
        var ratings = Graph?.RatingsForSeason(season.Number);
        var columns = ratings is null ? [] : RatingColumns(season.Episodes.Select(e => ratings.GetValueOrDefault(e.Number) ?? []));
        foreach (var item in season.Episodes)
            item.SetRatings(ratings?.GetValueOrDefault(item.Number) ?? [], columns);
    }

    // Every source any of the rows shows, in the order the fullest row shows them.
    private static List<RatingPick> RatingColumns(IEnumerable<IReadOnlyList<RatingPick>> rows) =>
        rows.OrderByDescending(r => r.Count).SelectMany(r => r).DistinctBy(r => r.Source).ToList();

    public override void Closed()
    {
        _closed = true;
        Graph?.Stop();
        _tick?.Dispose();
        _tick = null;
    }

    public override void Opened()
    {
        _closed = false;
        Facts.ShowEpisodes = _s.ShowCastEpisodeCount();
        if (ShowsEpisodeFrames != _s.ShowEpisodeFrames())
        {
            ShowsEpisodeFrames = !ShowsEpisodeFrames;
            foreach (var item in _items.Values.OfType<EpisodeItem>()) item.RaiseFrameShown();
        }

        if (Graph is { } graph && (IsOnline || _graphCanLoad)) _ = graph.LoadAsync(); // the rest, and edits made meanwhile

        // Coming back to a page it left: "Updated 5 min ago" has to catch up and start counting again.
        if (ShowUpdated)
        {
            OnPropertyChanged(nameof(UpdatedText));
            StartTicking();
        }
    }

    internal static string? YearOf(int? year, int? endYear) =>
        year is not { } y ? null
        : endYear is { } end && end != y ? string.Create(CultureInfo.InvariantCulture, $"{y}–{end}")
        : y.ToString(CultureInfo.InvariantCulture);

    /// <summary>"1 h 35 min", or "45 min" under an hour. Null for a show.</summary>
    internal static string? LengthOf(TitleKind kind, int? runtimeMin) =>
        kind != TitleKind.Movie || runtimeMin is not ({ } m and > 0) ? null
        : m < 60 ? string.Create(CultureInfo.InvariantCulture, $"{m} min")
        : m % 60 == 0 ? string.Create(CultureInfo.InvariantCulture, $"{m / 60} h")
        : string.Create(CultureInfo.InvariantCulture, $"{m / 60} h {m % 60} min");

    /// <summary>"45 min an episode". Null for a movie, and for a show no source gives a length for.</summary>
    internal static string? EpisodeLengthOf(TitleKind kind, TitleFacts? facts) =>
        kind == TitleKind.Show && facts?.RuntimeMin is { } m and > 0 ? string.Create(CultureInfo.InvariantCulture, $"{m} min an episode") : null;

    private bool Shown(TitleFields field) => Facts.Fields.HasFlag(field);

    private static string? RatingOf(double? rating) =>
        rating is { } r && r > 0 ? "★ " + r.ToString("0.0", CultureInfo.InvariantCulture) : null;

    private void ShowRatings(double? shown, RatingSource? from, double? tmdb, double? imdb, int tmdbVotes, int imdbVotes)
    {
        Ratings = _s.VisibleRatings.Shown(RatingProjection.Of(shown is > 0 ? shown : null, from ?? RatingSource.Tmdb,
            tmdb, imdb, tmdbVotes, imdbVotes));
        RatingText = RatingOf(Ratings.Count > 0 ? Ratings[0].Value : null);
    }

    private void ShowPoster(string? path)
    {
        if (path == _posterPath) return;

        _posterPath = path;
        if (path is null) PosterLocalPath = null;
        else _poster = LoadPosterAsync(path);
    }

    private async Task LoadPosterAsync(string path)
    {
        var local = await _s.Posters.LoadAsync(path, CancellationToken.None); // resumes on the UI thread
        if (path == _posterPath) PosterLocalPath = local;
    }

    // The item the last refresh made for this season, episode or file, brought up to date. A new one when there was none.
    private static T Reuse<T>(
        Dictionary<(TargetKind, int), EditableItem> known, Dictionary<(TargetKind, int), EditableItem> next,
        (TargetKind, int) key, Action<T> refresh, Func<T> create)
        where T : EditableItem
    {
        var item = known.GetValueOrDefault(key) as T;
        if (item is not null) refresh(item);
        else item = create();
        next[key] = item;
        return item;
    }

    // The list under the graph: the listed season's episodes, each with its parts, then the files that belong to no episode. Only one season's
    // rows exist at a time and every row has the same height, so the scroll bar does not move as the list scrolls.
    private void SyncRows(IReadOnlyList<EpisodeItem> files)
    {
        var rows = new List<object>();
        if (_selected is { } season)
        {
            var at = Seasons.ToList().IndexOf(season);
            season.SetNeighbours(at > 0, at >= 0 && at < Seasons.Count - 1);
            SetRowDetails(season);
            rows.AddRange(season.Episodes.SelectMany(e => e.Parts.Prepend(e)));
        }

        ListedSeason = _selected;
        if (ShowFiles)
        {
            rows.Add(FilesHeader.OtherFiles);
            rows.AddRange(files);
        }

        if (_extras.Count > 0)
        {
            rows.Add(FilesHeader.Extras);
            rows.AddRange(_extras);
        }

        CollectionSync.Sync(Rows, rows);
        ListHeight = rows.Sum(r => r is FilesHeader ? FilesHeaderHeight : r is ExtraItem || ListsMovieFiles ? FileRowHeight : RowHeight);
        foreach (var item in files) item.SetDetails(null, null, settled: true);
    }

    // ---- Edits ----

    internal Task RenameAsync(TargetKind kind, int id, string? name) => EditAsync("rename", () => _s.Edits.Rename(kind, id, name));

    internal Task SetHiddenAsync(TargetKind kind, int id, bool hidden) =>
        EditAsync(hidden ? "hide" : "show", () => _s.Edits.SetHidden(kind, id, hidden));

    internal Task SetWatchedAsync(int fileId, bool watched) =>
        EditAsync("change the watched state", () => _s.Library.SetWatched(fileId, watched));

    internal Task SetWatchedAsync(IReadOnlyCollection<int> fileIds, bool watched) =>
        EditAsync("change the watched state", () => _s.Library.SetTitleWatched(_titleId, fileIds, watched));

    internal Task ResetProgressAsync(int fileId) => EditAsync("reset the progress", () => _s.Library.ResetProgress(fileId));

    // The library raises Changed after an edit and the shell refreshes the page. Refreshing here as well keeps the page
    // right without the shell, at the price of one more read.
    private async Task EditAsync(string what, Action edit)
    {
        Notice = null;
        try
        {
            await Task.Run(edit);
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't {what}: {e.Message}");
        }

        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ToggleHiddenAsync() => SetHiddenAsync(TargetKind.Title, _titleId, !Header.IsHidden);

    /// <summary>
    /// A show: sets or clears the show's own mark, which leaves every episode as it is. A movie: marks its files watched,
    /// or unwatched when it is watched. Every file goes to the library, which changes those not that way already: a movie
    /// watched on a copy that is gone has no watched file here, and unwatching the one left takes its mark back.
    /// </summary>
    [RelayCommand]
    private Task ToggleWatchedAsync()
    {
        var target = !IsWatched;
        if (_kind == TitleKind.Show) return EditAsync("change the watched state", () => _s.Library.SetShowWatched(_titleId, target));

        var files = _files.Select(f => f.FileId).ToList();
        return EditAsync("change the watched state", () => _s.Library.SetTitleWatched(_titleId, files, target));
    }

    [RelayCommand]
    private Task MarkEpisodesWatchedAsync() => MarkEveryEpisodeAsync(true);

    [RelayCommand]
    private Task MarkEpisodesUnwatchedAsync() => MarkEveryEpisodeAsync(false);

    // Replaces what every episode says, which the show's own mark never does, so it asks first.
    private async Task MarkEveryEpisodeAsync(bool watched)
    {
        var prompt = new ConfirmPrompt(
            watched ? "Mark every episode watched?" : "Mark every episode unwatched?",
            "This can't be undone.",
            watched ? "Mark watched" : "Mark unwatched");
        if (!await _s.Confirm(prompt)) return;

        await EditAsync("change the watched state", () => _s.Library.SetShowEpisodesWatched(_titleId, watched));
    }

    // Everything watched of the title goes back to unwatched. A show asks first: it can be many episodes.
    [RelayCommand]
    private async Task ResetTitleProgressAsync()
    {
        if (_kind == TitleKind.Show && !await _s.Confirm(ProgressReset.Prompt(Header.Name))) return;

        await EditAsync("reset the progress", () => _s.Library.ResetTitles([_titleId]));
    }

    // ---- Playing ----

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private async Task PlayAsync()
    {
        if (SentToSettings()) return;

        if (_playFileId is { } file) await _s.Launcher.PlayAsync(file);
    }

    /// <summary>The players a row's menu offers under "Play in".</summary>
    internal IReadOnlyList<PlayerChoice> Players { get; private set; } = [];

    public bool CanChooseTracks => _playFileId is not null && Players.Any(p => p.SupportsTrackPreferences);

    public bool HasEditedTracks => _titleId is { } id && _s.HasEditedTracks(id);

    public string TracksMenuHeader => HasEditedTracks ? "Set audio & subtitles (edited)" : "Set audio & subtitles";

    public bool CanShowMediaInfo => _s.FilesHere && _playFileId is not null;

    [RelayCommand]
    private async Task ChooseTracksAsync()
    {
        if (_titleId is { } id && await _s.EditTitleTracksAsync(id, Header.Name, _playFileId))
        {
            OnPropertyChanged(nameof(HasEditedTracks));
            OnPropertyChanged(nameof(TracksMenuHeader));
        }
    }

    internal async Task EditFileTracksAsync(int fileId)
    {
        if (_titleId is { } id && await _s.EditTitleTracksAsync(id, Header.Name, fileId))
        {
            OnPropertyChanged(nameof(HasEditedTracks));
            OnPropertyChanged(nameof(TracksMenuHeader));
        }
    }

    [RelayCommand]
    private Task ShowMediaInfoAsync() => _titleId is { } id && _playFileId is { } file
        ? _s.ShowMediaInfoAsync(id, Header.Name, file)
        : Task.CompletedTask;

    internal Task ShowFileMediaInfoAsync(int fileId, string label) => _titleId is { } id
        ? _s.ShowMediaInfoAsync(id, label, fileId)
        : Task.CompletedTask;

    /// <param name="playerId">The player for this one start. Null for the one Play names.</param>
    internal Task PlayFileAsync(int fileId, string? playerId = null, bool fromStart = false)
    {
        if (playerId is null && SentToSettings()) return Task.CompletedTask;

        return _s.Launcher.PlayAsync(fileId, playerId, fromStart);
    }

    /// <summary>Plays an extra from the start. Nothing of it is kept.</summary>
    internal Task PlayExtraAsync(int fileId) => SentToSettings() ? Task.CompletedTask : _s.Launcher.PreviewAsync(fileId);

    // With no player to play in, Play opens Settings, where one is chosen.
    private bool SentToSettings()
    {
        if (!_playerKnown || _playerName is not null) return false;

        _nav.OpenSettings();
        return true;
    }

    /// <summary>Shows the title's files in File Explorer.</summary>
    [RelayCommand]
    private Task RevealFilesAsync()
    {
        var fileIds = _files.Select(f => f.FileId).ToList();
        return _s.RevealAsync(_ => fileIds);
    }

    /// <summary>The files are on this PC, so a row's menu offers File Explorer.</summary>
    internal bool FilesHere => _s.FilesHere;

    private Task RevealFileAsync(int fileId) => _s.RevealAsync(_ => [fileId]);

    /// <summary>Media info and File Explorer, for a file on this PC.</summary>
    internal IReadOnlyList<MenuEntry> FileMenu(int fileId, string name, bool missing)
    {
        if (!FilesHere) return [];

        var file = new List<MenuEntry>(2);
        if (!missing) file.Add(new("Media info", () => ShowFileMediaInfoAsync(fileId, name)));
        file.Add(new(TitleServices.RevealEntry, () => RevealFileAsync(fileId)));
        return file;
    }


    /// <summary>"Watch together" shows: this run has rooms, and Play has a file to start.</summary>
    public bool CanWatchTogether => CanStartRooms && _playFileId is not null;

    /// <summary>A file's "Watch together" can open a room in this run.</summary>
    internal bool CanStartRooms => _s.Party is not null;

    /// <summary>Opens a room on the file Play would start, with this device as host.</summary>
    [RelayCommand(CanExecute = nameof(CanWatchTogether))]
    private Task WatchTogetherAsync() => _playFileId is { } file ? StartRoomAsync(file) : Task.CompletedTask;

    /// <summary>Opens a room on the file with this device as host. Why it couldn't goes to the activity log.</summary>
    internal Task StartRoomAsync(int fileId) => _s.Party?.StartRoomAsync(fileId) ?? Task.CompletedTask;

    private void RaisePlaybackActionsChanged()
    {
        OnPropertyChanged(nameof(CanWatchTogether));
        OnPropertyChanged(nameof(CanChooseTracks));
        OnPropertyChanged(nameof(CanShowMediaInfo));
        OnPropertyChanged(nameof(ShowMore));
        RaiseMenuSeparatorsChanged();
        WatchTogetherCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Back() => GoBack();

    public override bool GoBack()
    {
        _nav.Back();
        return true;
    }

    // ---- Fix match ----

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task FixMatchAsync()
    {
        Notice = null;
        if (ConnectionProblem() is { } problem)
        {
            Notice = problem;
            return;
        }

        if (_files.Count == 0) return;

        var fileIds = await AllFilesAsync();
        if (fileIds.Count == 0 || await MatchMover.AskAsync(_s, fileIds, Header.Name, _kind, _pickedByHand) is not { } answer) return;

        if (answer.Pick is { } choice) await PickMatchAsync(fileIds, choice, answer.ShowOnly);
        else await MatchAutomaticallyAsync();
    }

    private string? ConnectionProblem() => MatchProblems.Of(_s.Hub.Current);

    // Every file of the title is moved to the pick.
    private async Task PickMatchAsync(IReadOnlyList<int> fileIds, SearchCandidate choice, bool showOnly)
    {
        var (moved, problem) = await MatchMover.MoveAsync(_s.Edits, _s.Hub, fileIds, choice, showOnly: showOnly);
        if (problem is not null)
        {
            Notice = problem;
            if (moved == 0) return;
        }

        _ = MatchMover.IdentifyRestAsync(_s);
        await ShowFixedMatchAsync(choice);
    }

    // The pick is taken back and the files are identified again. The page goes where they end up.
    private async Task MatchAutomaticallyAsync()
    {
        var (files, problem) = await MatchMover.ForgetAsync(_s.Edits, _s.Hub, _titleId);
        Notice = problem;
        if (files.Count == 0) return;

        Notice = "Searching again\u2026";
        await MatchMover.IdentifyRestAsync(_s);

        int? target = null;
        var stays = true;
        (bool Stays, int? Target) Find() => _s.Library.Title(_titleId) is not null
            ? (true, null)
            : (false, files.Select(_s.Edits.TitleOfFile).FirstOrDefault(id => id is not null));
        await _relocateQuery.RunAsync(Find, found => (stays, target) = found);

        if (stays)
        {
            // The connection can drop, or the request limit run out, mid-search: the files then wait where they are.
            Notice = MatchProblems.OfAutomatic(_s.Hub.Current);
            await RefreshAfterMetadataChangeAsync();
        }
        else if (_closed) return;
        else if (target is { } id) _nav.Replace(id);
        else _nav.Back();
    }

    // The file moved to the title TMDB's pick stands for. This page is still there when other files stay on it.
    // Otherwise show the new title, or step back when it can't be found.
    private async Task ShowFixedMatchAsync(SearchCandidate choice)
    {
        int? target = null;
        var stays = true;
        (bool Stays, int? Target) Find()
        {
            if (_s.Library.Title(_titleId) is not null) return (true, null);

            foreach (var card in _s.Library.SearchLocal(choice.Name, 10))
            {
                if (_s.Library.Title(card.TitleId) is { } t && t.TmdbId == choice.TmdbId && t.Kind == choice.Kind)
                    return (false, card.TitleId);
            }

            return (false, null);
        }

        await _relocateQuery.RunAsync(Find, found => (stays, target) = found);

        if (stays) await RefreshAfterMetadataChangeAsync();
        else if (target is { } id) _nav.Replace(id);
        else _nav.Back();
    }

    // ---- Check episodes ----

    /// <summary>A show identified with TMDB offers "Check episodes" to its owner.</summary>
    public bool CanCheckEpisodes => CanEdit && _kind == TitleKind.Show && _refreshTmdbId is not null;

    /// <summary>
    /// Reads the show's files again and shows what would change. The rows the viewer ticks are stored, after a
    /// question when one replaces their own match. Nothing changes until then.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task CheckEpisodesAsync()
    {
        Notice = null;
        if (ConnectionProblem() is { } problem)
        {
            Notice = problem;
            return;
        }

        EpisodeRepairProposal proposal;
        try
        {
            Notice = "Checking episodes\u2026";
            proposal = await Task.Run(() => _s.Edits.ProposeEpisodeRepairsAsync(_titleId, CancellationToken.None));
            Notice = null;
        }
        catch (MetadataUnavailableException e)
        {
            Notice = MatchProblems.Of(e.Problem);
            return;
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't check the episodes: {e.Message}");
            Notice = $"Couldn't check the episodes: {e.Message}";
            return;
        }

        if (proposal.Changes.Count == 0 && proposal.Skipped.Count == 0)
        {
            await _s.Dialogs.Message("Every file is on the right episode.");
            return;
        }

        if (await _s.ConfirmEpisodeRepair(new ConfirmEpisodeRepairViewModel(proposal)) is not { } chosen) return;

        var ticked = chosen.Ticked();
        if (ticked.Count == 0) return;
        if (chosen.TickedOverrides > 0 && !await _s.Confirm(new ConfirmPrompt(
                $"Change {Plural.Of(chosen.TickedOverrides, "match")} you made?",
                "Files you matched yourself or that were on a film move to the episodes shown.",
                "Change")))
        {
            return;
        }

        try
        {
            var outcome = await Task.Run(() => _s.Edits.ApplyEpisodeRepairsAsync(proposal, ticked, CancellationToken.None));
            Notice = outcome.Skipped.Count == 0
                ? null
                : $"Fixed {Plural.Of(outcome.Applied.Count, "file")}. Skipped {Plural.Of(outcome.Skipped.Count, "file")} that changed since the check.";
        }
        catch (MetadataUnavailableException e)
        {
            Notice = MatchProblems.Of(e.Problem);
            return;
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't fix the episodes: {e.Message}");
            Notice = $"Couldn't fix the episodes: {e.Message}";
            return;
        }

        await RefreshAfterMetadataChangeAsync();
    }

    // ---- One file ----

    /// <summary>A file's row offers "Set episode" on a show that has episodes to pick from.</summary>
    internal bool CanSetEpisode => CanEdit && _kind == TitleKind.Show && Seasons.Count > 0;

    /// <summary>
    /// Asks which episode the file is, and links it there by hand, with the other parts of its story when the dialog
    /// was left to take them along.
    /// </summary>
    internal async Task SetEpisodeAsync(int fileId, string name)
    {
        if (!CanSetEpisode) return;

        TitleDetailsView? show;
        NamedParts named;
        try
        {
            (show, named) = await Task.Run(() => (_s.Library.Title(_titleId), _s.Edits.PartsNamedLike(fileId)));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't load the episodes: {e.Message}");
            return;
        }

        if (show is null) return;

        var picker = new EpisodePickerViewModel(name, show, fileId, ListedSeason?.Number, named);
        if (await _s.Dialogs.ChooseEpisode(picker) is not { } answer) return;

        var others = picker.OthersToSet;
        await EditAsync("set the episode", () =>
        {
            _s.Edits.SetEpisode(fileId, answer.EpisodeId, answer.Part);
            foreach (var other in others) _s.Edits.SetEpisode(other.FileId, answer.EpisodeId, other.Part);
        });
    }

    /// <summary>"Fix match" for one file: it moves to the title picked and the title's other files stay.</summary>
    internal async Task FixFileMatchAsync(int fileId, string name)
    {
        if (!CanEdit) return;

        Notice = null;
        if (ConnectionProblem() is { } problem)
        {
            Notice = problem;
            return;
        }

        if (await MatchMover.AskAsync(_s, [fileId], name, _kind, automatic: false) is not { Pick: { } choice } answer) return;

        var (moved, failure) = await MatchMover.MoveAsync(_s.Edits, _s.Hub, [fileId], choice, alone: true, showOnly: answer.ShowOnly);
        Notice = failure;
        if (moved > 0) await ShowFixedMatchAsync(choice);
    }

    // The page lists one file for an episode. A change to the whole title takes every file of it: the other versions
    // and the missing files too, which would otherwise stay behind on the old title.
    private async Task<IReadOnlyList<int>> AllFilesAsync()
    {
        try
        {
            return await Task.Run(() => _s.Edits.FileIdsOf(_titleId));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't load the title's files: {e.Message}");
            return [];
        }
    }

    // ---- Not a movie or show ----

    /// <summary>
    /// Takes the title out of the library: every file is marked "not media" and is not identified again. The Folders
    /// page lists such files and can add them back.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task NotMediaAsync()
    {
        if (_files.Count == 0) return;
        if (!await _s.ConfirmNotMedia(Header.Name)) return;

        var fileIds = await AllFilesAsync();
        if (fileIds.Count == 0) return;

        try
        {
            await Task.Run(() =>
            {
                foreach (var fileId in fileIds) _s.Edits.MarkNotMedia(fileId);
            });
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't mark it as not a movie or show: {e.Message}");
            Notice = $"Couldn't mark it as not a movie or show: {e.Message}";
            return;
        }

        _nav.Back(); // the title has no files left
    }

    // ---- Remove from library ----

    /// <summary>Takes the title out of the library once its files are gone from disk.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RemoveMissingAsync() => RemoveMissingAsync(TargetKind.Title, _titleId, Header.Name);

    /// <summary>The same for one episode or file of the title, from its row's menu.</summary>
    internal async Task RemoveMissingAsync(TargetKind kind, int id, string name)
    {
        if (!CanEdit) return;

        Notice = null;
        var removed = 0;
        try
        {
            var after = await Task.Run(() => _s.Edits.AfterRemovingMissing(kind, [id]));
            if (!await _s.Confirm(MissingFiles.Prompt(name, after))) return;

            removed = await Task.Run(() => _s.Edits.RemoveMissing(kind, id));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't remove from the library: {e.Message}");
        }

        await RefreshAsync();
        if (NotFound) _nav.Back(); // the title has no files left
        else if (removed == 0) Notice = MissingFiles.NothingRemoved;
    }

    // ---- Delete from disk ----

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task DeleteAsync()
    {
        DeleteSummary = [];
        DeletePreview? preview = null;
        await _previewQuery.RunAsync(() => _s.Edits.PreviewDelete(_titleId), p => preview = p);
        if (preview is null) return;

        if (preview.Files.Count == 0)
        {
            DeleteSummary = [DiskDelete.NothingToDelete];
            return;
        }

        if (!await _s.ConfirmDelete(preview)) return;

        (DeleteSummary, _) = await DiskDelete.RunAsync(_s.Edits, _s.Hub, preview);
        await RefreshAsync();
        if (NotFound) _nav.Back();
    }

    [RelayCommand]
    private void DismissSummary() => DeleteSummary = [];
}
