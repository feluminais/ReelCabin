using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What the graph colours the cells by: how far the viewer got, or what TMDB's viewers rate them.</summary>
public enum GraphMode { Progress, Ratings }

/// <summary>Where a library episode stands. <see cref="Unknown"/> is an episode of a show that is not in the library.</summary>
public enum EpisodeState { Unknown, NoFile, Missing, Unwatched, Started, Watched, WatchedNoFile }

/// <summary>One episode on the graph: its place, its rating (null while nobody rated it), where the viewer is with it, and what the hover card shows.</summary>
/// <param name="Rating">The rating shown first, which colours the cell.</param>
/// <param name="Progress">0 to 1, how far through the file the viewer is. Only for <see cref="EpisodeState.Started"/>.</param>
/// <param name="Ratings">Every rating of the episode with its source, the one shown first leading. Null for none.</param>
/// <param name="IsEdited">The rating in the cell was entered by hand.</param>
/// <param name="IsFallback">The cell shows the other source's rating, as the first source has none (the Auto view).</param>
/// <param name="ImdbFromFile">The IMDb rating came from the IMDb pack, not from OMDb.</param>
public sealed record GraphEpisode(
    int Season,
    int Number,
    string Name,
    double? Rating,
    int VoteCount,
    string? Overview,
    string? StillPath,
    EpisodeState State = EpisodeState.Unknown,
    double Progress = 0,
    bool Hidden = false,
    int? RuntimeMin = null,
    string? AirDate = null,
    string? StatusText = null,
    IReadOnlyList<RatingPick>? Ratings = null,
    string? RatingNote = null,
    DateOnly? Airs = null,
    bool IsEdited = false,
    bool IsFallback = false,
    bool ImdbFromFile = false)
{
    /// <summary>What stands in the cell of an episode that has not aired and has no rating: to be released.</summary>
    public const string ToBeReleased = "TBR";

    /// <summary>
    /// The rating as drawn on the cell and used for its colour: one decimal. Without one, "TBR" for an episode with
    /// an air date still ahead (<see cref="Airs"/>) and "?" for any other.
    /// </summary>
    public string RatingText => Rating is { } r ? Rounded(r).ToString("0.0", CultureInfo.InvariantCulture)
        : Airs is not null ? ToBeReleased : "?";

    public double? RoundedRating => Rating is { } r ? Rounded(r) : null;

    private static double Rounded(double rating) => Math.Round(rating, 1, MidpointRounding.AwayFromZero);

    public string Subtitle => $"Season {Season} Episode {Number}";

    /// <summary>What else is known, comma-separated: where the viewer is, the air date, the length, the votes.</summary>
    public string Facts => string.Join(", ", new[]
    {
        StatusText,
        AirDate,
        RuntimeMin is { } m ? $"{m} min" : null,
        VoteCount > 0 ? $"{VoteCount.ToString("N0", CultureInfo.InvariantCulture)} {(VoteCount == 1 ? "vote" : "votes")}" : null,
    }.Where(s => !string.IsNullOrEmpty(s)));
}

public sealed record GraphSeason(int Number, IReadOnlyList<GraphEpisode> Episodes);

public sealed record GraphSeasonChoice(int? Number, string? Name = null)
{
    public string Label => Number is { } n ? SeasonDetails.FormatSeasonName(n, Name) : "All seasons";

    public override string ToString() => Label;
}

/// <summary>A season of a library show as the graph needs it.</summary>
public sealed record LibrarySeason(int Number, IReadOnlyList<LibraryEpisode> Episodes);

public sealed record LibraryEpisode(
    int Number, string Name, string? AirDate, int? RuntimeMin, bool Hidden, EpisodeState State, double Progress, string StatusText);

/// <summary>
/// The episode graph of a show: every season's episodes as cells. A show that is not in the library shows TMDB's ratings,
/// filled in as the seasons arrive (the request queue paces them, so a 30-season show takes a couple of seconds and the
/// page never waits for it). A library show shows where the viewer is with each episode, and takes TMDB's ratings,
/// descriptions and stills from the same seasons when it can reach them. A season that did not arrive is counted in
/// <see cref="Status"/> and <see cref="LoadCommand"/> asks for only those again.
/// </summary>
/// <remarks>
/// Everything here runs on the UI thread. One load runs at a time: <c>_run</c> is its cancellation source, and null
/// when none runs. <see cref="Stop"/> ends a load by clearing <c>_run</c> and cancelling it. The stopped load checks its
/// token after every await and leaves without touching the state, so a load started right after sees none of it.
/// </remarks>
[SuppressMessage("Design", "CA1001", Justification = "LoadAsync disposes the cancellation source it creates.")]
public sealed partial class EpisodeGraphViewModel : ObservableObject
{
    private readonly int _tmdbId;
    private readonly ObservableCollection<GridSourceOption> _sourceOptions = []; // the options stay the same objects
    private bool _tmdbRated; // TMDB answers for the show's seasons, so they carry its episode ratings
    private readonly IReadOnlyList<int> _numbers;
    private IReadOnlyDictionary<int, string>? _seasonNames;
    private readonly ISearchService _search;
    private readonly Dictionary<int, SeasonDetails> _loaded = [];
    private readonly HashSet<int> _pending; // seasons to ask for. One that failed, or came without some ratings, stays
    private readonly HashSet<int> _failed = []; // of those, the seasons the last attempt got nothing for
    private readonly HashSet<int> _omdbAsked = []; // the loaded seasons that were asked for with OMDb's own scores
    private readonly RatingVisibility _visible; // the switches in Settings: what cards and the Auto view show
    private RatingVisibility _shown; // those, with the ratings of the source picked for the graph on
    private readonly ActivityHub? _hub;
    private readonly string? _showName;
    private IReadOnlyList<LibrarySeason>? _library;
    private CancellationTokenSource? _run;
    private string? _lastError; // what the last load's failed request said, for Activity

    /// <param name="seasonNumbers">The show's seasons. Season 0 (the specials) is not part of the graph.</param>
    /// <param name="loadStill">Turns a still's TMDB path into a local file (the poster loader). Null when there is none.</param>
    /// <param name="library">The show is in the library: the graph starts on the viewer's progress and takes ratings as a second view.</param>
    /// <param name="ratings">Which ratings are shown. Null shows all.</param>
    public EpisodeGraphViewModel(
        int tmdbId, IEnumerable<int> seasonNumbers, ISearchService search, Func<string, CancellationToken, Task<string?>> loadStill,
        bool library = false, RatingVisibility? ratings = null, ActivityHub? hub = null, string? showName = null,
        IReadOnlyDictionary<int, string>? seasonNames = null)
    {
        _visible = _shown = ratings ?? RatingVisibility.All;
        _tmdbId = tmdbId;
        _tmdbRated = !ImdbKeys.IsImdbKey(tmdbId); // what the key says, until a season says who answered
        _numbers = SeasonNumbers(seasonNumbers);
        _seasonNames = seasonNames;
        _pending = [.. _numbers];
        _search = search;
        _hub = hub;
        _showName = showName;
        IsLibrary = library;
        Mode = library ? GraphMode.Progress : GraphMode.Ratings;
        Card = new EpisodeCardViewModel(loadStill);

        _sourceOptions.Add(new(GridRatings.Auto));
        _sourceOptions.Add(new(GridRatings.Imdb));
        if (_tmdbRated) _sourceOptions.Add(new(GridRatings.Tmdb));
        _sourceOptions.Add(new(GridRatings.ImdbPack));
        UpdateSourceOptions();
    }

    public bool IsLibrary { get; }

    public bool Matches(int tmdbId, IEnumerable<int> numbers, RatingVisibility ratings, RatingSource lead) =>
        _tmdbId == tmdbId && _visible == ratings && LeadRating == lead && _numbers.SequenceEqual(SeasonNumbers(numbers));

    private static int[] SeasonNumbers(IEnumerable<int> numbers) => numbers.Where(n => n > 0).Distinct().Order().ToArray();

    public string Heading => IsLibrary ? "Episodes" : "Episode ratings";

    /// <summary>Stored ratings as this graph last read them (<see cref="RatingSwitches.DataRevision"/>).</summary>
    internal int DataRevision { get; init; }

    private int _dataRevision = -1;

    /// <summary>Which sources this PC can show. One it can't is offered, and opens Settings.</summary>
    internal GridSources Sources
    {
        get => _sources;
        init
        {
            _sources = value;
            UpdateSourceOptions();
        }
    }

    private GridSources _sources = GridSources.All;

    /// <summary>Opens Settings where the source can be set up: a key, or the IMDb pack.</summary>
    internal Action<GridRatings>? OpenSourceSettings { get; init; }

    /// <summary>Keeps a picked source for the next page.</summary>
    internal Action<GridRatings>? SaveSource { get; init; }

    /// <summary>The source the viewer picked. <see cref="ShownSource"/> is what applies.</summary>
    [ObservableProperty]
    public partial GridRatings Source { get; set; }

    partial void OnSourceChanged(GridRatings value)
    {
        UpdateSourceOptions();
        Rebuild();
        LoadOmdbScores();
    }

    /// <summary>The source the cells show: the picked one while it is offered and set up, else Auto.</summary>
    public GridRatings ShownSource =>
        SourceOptions.FirstOrDefault(o => o.Value == Source) is { IsAvailable: true } ? Source : GridRatings.Auto;

    /// <summary>
    /// The sources the viewer can pick between, Auto first. A source whose ratings are switched off in Settings is
    /// offered too: the switches are for cards and for Auto.
    /// </summary>
    public IReadOnlyList<GridSourceOption> SourceOptions => _sourceOptions;

    /// <summary>What the dot on a cell means in the Auto view ("From IMDb"). Null while no cell has one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFallbackLegend))]
    public partial string? FallbackLegend { get; private set; }

    public bool HasFallbackLegend => FallbackLegend is not null;

    [RelayCommand]
    private void PickSource(GridSourceOption option)
    {
        if (!option.IsAvailable)
        {
            OpenSourceSettings?.Invoke(option.Value);
            return;
        }

        if (Source == option.Value) return;

        Source = option.Value;
        SaveSource?.Invoke(option.Value);
    }

    /// <summary>
    /// Brings the graph in line with the app: the source chosen elsewhere, the sources set up since, and stored
    /// ratings that changed under it (the IMDb pack was loaded), which loads the seasons again from what is stored.
    /// </summary>
    public void Follow(GridSources sources, GridRatings chosen, int dataRevision)
    {
        var shown = ShownSource;
        if (_sources != sources)
        {
            _sources = sources;
            UpdateSourceOptions();
        }

        if (Source != chosen) Source = chosen;
        else if (ShownSource != shown) Rebuild();

        var first = _dataRevision < 0;
        var changed = _dataRevision != dataRevision;
        _dataRevision = dataRevision;
        if (changed && !first && (_run is not null || _loaded.Count > 0)) _ = ReloadAsync();
        else LoadOmdbScores();
    }

    private void UpdateSourceOptions()
    {
        foreach (var option in SourceOptions) option.IsAvailable = _sources.Has(option.Value);
        var shown = ShownSource;
        foreach (var option in SourceOptions) option.IsSelected = option.Value == shown;
        _shown = !_visible.ShowsAnySource ? _visible : shown switch
        {
            GridRatings.Tmdb => _visible with { Tmdb = true },
            GridRatings.Imdb or GridRatings.ImdbPack => _visible with { Imdb = true },
            _ => _visible,
        };
        UpdateAutoLabel();
    }

    // Auto names the source it leads with. An IMDb lead is the pack's while any loaded episode has the pack's rating,
    // OMDb's while only OMDb rated them, and before anything loaded, the pack's when this PC has it.
    private void UpdateAutoLabel()
    {
        if (_sourceOptions.FirstOrDefault(o => o.Value == GridRatings.Auto) is not { } auto) return;

        if (!_visible.ShowsAnySource)
        {
            auto.Leads = null;
            return;
        }

        var imdb = _loaded.Values.SelectMany(s => s.Episodes).Where(e => e.ImdbRating is not null);
        var pack = imdb.Any() ? imdb.Any(e => e.ImdbFromFile) : _sources.Pack;
        auto.Leads = AutoLead == RatingSource.Tmdb ? GridSourceOption.LabelOf(GridRatings.Tmdb)
            : GridSourceOption.LabelOf(pack ? GridRatings.ImdbPack : GridRatings.Imdb);
    }

    // The IMDb pack answers a season it rates, so OMDb's own scores come only when asked for: a request a season,
    // made for the seasons already here when the IMDb view is first shown.
    private void LoadOmdbScores()
    {
        if (ShownSource != GridRatings.Imdb) return;

        var unasked = _loaded.Keys.Where(n => !_omdbAsked.Contains(n)).ToList();
        if (unasked.Count == 0) return;

        Stop();
        _pending.UnionWith(unasked);
        _ = LoadAsync();
    }

    /// <summary>The seasons that arrived, in season order.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<GraphSeason> Seasons { get; private set; } = [];

    public ObservableCollection<GraphSeasonChoice> SeasonChoices { get; } = [new(null)];

    [ObservableProperty]
    public partial GraphSeasonChoice? SeasonChoice { get; set; }

    [ObservableProperty]
    public partial bool ShowSeasonPicker { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<GraphSeason> PlottedSeasons { get; private set; } = [];

    partial void OnSeasonChoiceChanged(GraphSeasonChoice? value) => UpdatePlot();

    private void UpdatePlot()
    {
        PlottedSeasons = ShowSeasonPicker && SeasonChoice?.Number is { } n
            ? Seasons.Where(s => s.Number == n).ToList() : Seasons;
    }

    private string? SeasonNameOf(int number) =>
        (_loaded.TryGetValue(number, out var details) ? details.Name : null)
        ?? (_seasonNames?.TryGetValue(number, out var name) == true ? name : null);

    internal void SetSeasonNames(IReadOnlyDictionary<int, string>? seasonNames)
    {
        if (seasonNames is not { Count: > 0 }) return;
        _seasonNames = seasonNames;
        UpdateSeasonChoices();
    }

    private void UpdateSeasonChoices()
    {
        var large = Seasons.Count > 1 && (_numbers.Count > 10 || Seasons.Sum(s => s.Episodes.Count) > 120 || Seasons.Any(s => s.Episodes.Count > 30));
        if (large)
        {
            var previous = SeasonChoice?.Number;
            var desired = Seasons.Select(s => new GraphSeasonChoice(s.Number, SeasonNameOf(s.Number))).ToList();
            if (!SeasonChoices.Skip(1).SequenceEqual(desired))
            {
                for (var i = 0; i < desired.Count; i++)
                {
                    var choice = desired[i];
                    if (i + 1 == SeasonChoices.Count)
                        SeasonChoices.Add(choice);
                    else if (SeasonChoices[i + 1].Number == choice.Number)
                    {
                        if (SeasonChoices[i + 1] != choice) SeasonChoices[i + 1] = choice;
                    }
                    else
                        SeasonChoices.Insert(i + 1, choice);
                }
                while (SeasonChoices.Count > desired.Count + 1) SeasonChoices.RemoveAt(SeasonChoices.Count - 1);
                var target = ShowSeasonPicker ? previous : SelectedSeason ?? Seasons[0].Number;
                SeasonChoice = SeasonChoices.FirstOrDefault(c => c.Number == target) ?? SeasonChoices[1];
            }
        }
        ShowSeasonPicker = large;
        UpdatePlot();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgressLegend), nameof(ShowRatingLegend))]
    public partial GraphMode Mode { get; set; }

    public bool ShowProgressLegend => Mode == GraphMode.Progress;

    public bool ShowRatingLegend => Mode == GraphMode.Ratings;

    /// <summary>A library show whose ratings arrived: the viewer can switch between progress and ratings.</summary>
    [ObservableProperty]
    public partial bool HasRatings { get; private set; }

    public bool ShowModes => IsLibrary && _tmdbId != 0 && _visible.ShowsAnySource;

    [RelayCommand]
    private void ShowProgress() => Mode = GraphMode.Progress;

    [RelayCommand]
    private void ShowRatings() => Mode = GraphMode.Ratings;

    /// <summary>The season whose episodes the page lists under the graph (library shows). Drawn as chosen in the graph.</summary>
    [ObservableProperty]
    public partial int? SelectedSeason { get; set; }

    partial void OnSelectedSeasonChanged(int? value)
    {
        if (ShowSeasonPicker && SeasonChoice?.Number is not null && SeasonChoices.FirstOrDefault(c => c.Number == value) is { } choice)
            SeasonChoice = choice;
    }

    /// <summary>The card for the episode under the pointer. Its <see cref="EpisodeCardViewModel.Episode"/> is null when none is.</summary>
    public EpisodeCardViewModel Card { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus), nameof(ShowStatus), nameof(ShowRetry))]
    public partial string? Status { get; private set; }

    public bool HasStatus => Status is not null;

    public bool ShowStatus => HasStatus && (!IsLibrary || _visible.ShowsAnySource);

    /// <summary>The last load ended with seasons still to ask for. False while one runs and after <see cref="Stop"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRetry))]
    public partial bool CanRetry { get; private set; }

    public bool ShowRetry => CanRetry && !IsLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRetry))]
    public partial bool IsLoading { get; private set; }

    /// <summary>Every season arrived and none of them lists an episode.</summary>
    [ObservableProperty]
    public partial bool HasNoEpisodes { get; private set; }

    public bool IsComplete => _pending.Count == 0;

    /// <summary>The viewer clicked a cell (season and episode) or a season's heading (episode null).</summary>
    public event Action<int, int?>? Chosen;

    private (int Season, int Episode)? _reveal;

    public event Action<int, int>? RevealRequested;

    public void Choose(int season, int? episode)
    {
        if (IsLibrary)
        {
            Chosen?.Invoke(season, episode);
        }
        else if (episode is { } number)
        {
            _reveal = (season, number);
            RevealIfReady();
        }
    }

    private void RevealIfReady()
    {
        if (_reveal is not { } target || !Seasons.Any(s => s.Number == target.Season && s.Episodes.Any(e => e.Number == target.Episode)))
            return;

        if (ShowSeasonPicker && SeasonChoice?.Number is not null)
            SeasonChoice = SeasonChoices.First(c => c.Number == target.Season);
        _reveal = null;
        RevealRequested?.Invoke(target.Season, target.Episode);
    }

    internal Func<int, int, IReadOnlyList<MenuEntry>>? EpisodeMenu { get; set; }

    /// <summary>Media info and File Explorer for an episode's file. The menu puts them after the ratings.</summary>
    internal Func<int, int, IReadOnlyList<MenuEntry>>? EpisodeFileMenu { get; set; }

    /// <summary>Each episode's ratings for its row under the graph: those the switches in Settings show.</summary>
    internal IReadOnlyDictionary<int, IReadOnlyList<RatingPick>> RatingsForSeason(int season) =>
        Seasons.FirstOrDefault(s => s.Number == season) is { } details
            ? details.Episodes.GroupBy(e => e.Number).ToDictionary(g => g.Key, g => RowRatings(g.First().Ratings))
            : new Dictionary<int, IReadOnlyList<RatingPick>>();

    private IReadOnlyList<RatingPick> RowRatings(IReadOnlyList<RatingPick>? ratings) =>
        ratings is null ? [] : _shown == _visible ? ratings : ratings.Where(r => _visible.Allows(r.Source)).ToList();

    /// <summary>Call on the UI thread. A library show hands over its seasons again whenever the library changed.</summary>
    public void SetLibrary(IReadOnlyList<LibrarySeason> seasons)
    {
        _library = seasons;
        Rebuild();
    }

    /// <summary>
    /// Reads the ratings entered by hand, then loads the seasons that are not here yet. Returns when they all arrived
    /// or failed, or <see cref="Stop"/> ran. At once while another load runs.
    /// </summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_run is not null) return;

        using var run = new CancellationTokenSource();
        _run = run;
        if (_dataRevision < 0) _dataRevision = DataRevision;
        var asked = !IsComplete;
        if (asked) ShowLoading();
        try
        {
            await ReadRatingEditsAsync(run.Token); // a season that lost its edit elsewhere is asked for again
            if (!IsComplete)
            {
                asked = true;
                ShowLoading();
                await LoadPendingAsync(run.Token);
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            _hub?.Log(ActivityLevel.Error, $"Couldn't load episode ratings for {ShowName}.", e.Message);
        }

        if (!ReferenceEquals(_run, run)) return; // Stop ran, and set the state it leaves

        _run = null;
        if (!asked) return; // every season is here, as it was

        IsLoading = false;
        ShowOutcome();
    }

    private void ShowLoading()
    {
        IsLoading = true;
        CanRetry = false;
    }

    // Asks for each pending season once. Every await is followed by a look at the token: after Stop nothing is written.
    private async Task LoadPendingAsync(CancellationToken ct)
    {
        _lastError = null;
        var asking = _numbers.Where(_pending.Contains).ToArray();
        var done = _numbers.Count - asking.Length;
        foreach (var number in asking)
        {
            Status = $"Loading {++done} of {_numbers.Count}";
            SeasonDetails? details = null;
            var omdbScores = ShownSource == GridRatings.Imdb;
            try
            {
                var answer = await _search.GetOnlineSeasonAsync(_tmdbId, number, omdbScores, ct);
                details = answer.Value;
                if (answer.Problem is { } problem) _lastError = ProblemText.Line(problem);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                _lastError = e.Message;
            }

            ct.ThrowIfCancellationRequested();
            if (details is null)
            {
                _failed.Add(number);
                continue;
            }

            _failed.Remove(number);
            _loaded[number] = details;
            if (omdbScores) _omdbAsked.Add(number);
            else _omdbAsked.Remove(number);
            NoteSource(details);
            if (RatingsIssueOf(details) is null) _pending.Remove(number);
            Rebuild();
        }
    }

    // A show keyed by its IMDb number is TMDB's too once TMDB has been found to have it.
    private void NoteSource(SeasonDetails season)
    {
        var tmdbRated = season.AnsweredBy(TitleSource.Tmdb, _tmdbId);
        if (tmdbRated == _tmdbRated) return;

        _tmdbRated = tmdbRated;
        // TMDB's place is before the IMDb pack. The other options stay, so the picker keeps its focus.
        if (!tmdbRated) _sourceOptions.Remove(_sourceOptions.First(o => o.Value == GridRatings.Tmdb));
        else _sourceOptions.Insert(_sourceOptions.Count - 1, new(GridRatings.Tmdb));
        UpdateSourceOptions();
    }

    // What a finished load leaves on the page and in Activity.
    private void ShowOutcome()
    {
        Rebuild(); // the cells of a season that failed now say so
        var failed = _failed.Count;
        Status = _pending.Count > failed ? "Some ratings didn't load"
            : failed == 1 ? "1 season didn't load"
            : failed > 1 ? $"{failed} seasons didn't load"
            : IsLibrary && ShowModes && !HasRatings ? "No episode ratings available"
            : null;
        CanRetry = !IsComplete;
        HasNoEpisodes = !IsLibrary && failed == 0 && Seasons.Count == 0;
        ReportLoad();
    }

    /// <summary>
    /// The page is not on screen: stop asking TMDB. What already arrived stays, and the next <see cref="LoadAsync"/>
    /// asks for the rest.
    /// </summary>
    public void Stop()
    {
        if (_run is not { } run) return;

        _run = null;
        run.Cancel();
        IsLoading = false;
        CanRetry = false;
        Status = null;
    }

    /// <summary>Asks for every season again. What is on screen stays until its season arrives.</summary>
    public Task ReloadAsync()
    {
        Stop();
        _pending.UnionWith(_numbers);
        return LoadAsync();
    }

    private void Rebuild()
    {
        if (_dataRevision < 0) _dataRevision = DataRevision;
        Seasons = _library is { } library ? FromLibrary(library) : FromOnline();
        UpdateSeasonChoices();
        HasRatings = Seasons.Any(s => s.Episodes.Any(e => e.Ratings is { Count: > 0 }));
        FallbackLegend = Seasons.Any(s => s.Episodes.Any(e => e.IsFallback))
            ? $"From {ProviderLinks.Name(AutoLead == RatingSource.Imdb ? RatingSource.Tmdb : RatingSource.Imdb)}"
            : null;
        UpdateAutoLabel();
        UpdateMissingRatings();
        RevealIfReady();
    }

    // The season came, but not as the source has it now: null when that takes nothing from what is shown.
    private SeasonRatingsIssue? RatingsIssueOf(SeasonDetails? details) => details?.RatingsIssue switch
    {
        SeasonRatingsIssue.RefreshFailed => SeasonRatingsIssue.RefreshFailed,
        SeasonRatingsIssue.ImdbUnavailable when _shown.Imdb => SeasonRatingsIssue.ImdbUnavailable,
        _ => null,
    };

    // The cell shows the picked source's rating. Ratings keeps every rating, as Auto orders them, for the hover card.
    // In the IMDb view the IMDb rating is OMDb's own where the pack's leads and OMDb gave one.
    private GraphEpisode WithRatings(GraphEpisode episode, EpisodeDetails? details)
    {
        var source = ShownSource;
        if (source == GridRatings.Imdb) details = details?.RatedByOmdb();
        var ratings = RatingsOf(episode.Season, episode.Number, details);
        var fromFile = details?.ImdbFromFile == true;
        if (Shown(source, ratings, fromFile) is { } shown)
        {
            var votes = shown.IsEdited || details is null ? 0 : shown.Source == RatingSource.Imdb ? details.ImdbVotes
                : details.RatingFrom != RatingSource.Imdb ? details.VoteCount : 0;
            return episode with
            {
                Rating = shown.Value, VoteCount = votes, Ratings = ratings, IsEdited = shown.IsEdited, ImdbFromFile = fromFile,
                IsFallback = source == GridRatings.Auto && shown.Source != AutoLead,
            };
        }

        var airs = AirsLater(episode, details);
        var note = airs is null && ratings.Count > 0 ? NoRatingFrom(source) : BlankNote(episode.Season, details, airs);
        return episode with { Ratings = ratings, RatingNote = note, Airs = airs, ImdbFromFile = fromFile };
    }

    // The rating of the source. An IMDb score edited by hand counts for both IMDb views.
    private static RatingPick? Shown(GridRatings source, IReadOnlyList<RatingPick> ratings, bool fromFile)
    {
        foreach (var r in ratings)
        {
            var fits = source switch
            {
                GridRatings.Tmdb => r.Source == RatingSource.Tmdb,
                GridRatings.Imdb => r.Source == RatingSource.Imdb && (r.IsEdited || !fromFile),
                GridRatings.ImdbPack => r.Source == RatingSource.Imdb && (r.IsEdited || fromFile),
                _ => true,
            };
            if (fits) return r;
        }

        return null;
    }

    private static string NoRatingFrom(GridRatings source) => source switch
    {
        GridRatings.Tmdb => "No TMDB rating",
        GridRatings.Imdb => "No IMDb rating from OMDb",
        _ => "Not in the IMDb pack",
    };

    // The air date when it is still ahead: the source's, else the one the library row carries.
    private static DateOnly? AirsLater(GraphEpisode episode, EpisodeDetails? details)
    {
        var date = details?.AirDate
            ?? (DateOnly.TryParseExact(episode.AirDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var listed)
                ? listed
                : (DateOnly?)null);
        return date > DateOnly.FromDateTime(DateTime.UtcNow) ? date : null;
    }

    // Why the cell has no rating, for the hover card.
    private string BlankNote(int season, EpisodeDetails? details, DateOnly? airs)
    {
        if (!_visible.ShowsAnySource) return "Ratings hidden in Settings";
        if (airs is { } date) return $"Airs {date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
        if (_tmdbId == 0) return "Match this show to load ratings";
        if (_failed.Contains(season)) return "This season's ratings didn't load";

        switch (RatingsIssueOf(_loaded.GetValueOrDefault(season)))
        {
            case SeasonRatingsIssue.ImdbUnavailable:
                return "IMDb ratings didn't load";
            case SeasonRatingsIssue.RefreshFailed:
                return "No stored rating. The refresh failed.";
        }

        if (_pending.Contains(season)) return "Ratings are loading";
        if (details is null) return "Not in the provider's episode list";

        return ShownSources() switch
        {
            [] => "TMDB rating unavailable",
            [var source] => $"{ProviderLinks.Name(source)} rating unavailable",
            _ => "IMDb and TMDB ratings unavailable",
        };
    }

    private List<GraphSeason> FromOnline() =>
        _numbers.Where(_loaded.ContainsKey)
            .Select(n => new GraphSeason(n, _loaded[n].Episodes
                .Where(e => e.Number > 0)
                .DistinctBy(e => e.Number)
                .OrderBy(e => e.Number)
                .Select(e => WithRatings(new GraphEpisode(n, e.Number, e.Name, null, 0, e.Overview, e.StillPath,
                    RuntimeMin: e.RuntimeMin, AirDate: e.AirDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), e))
                .ToList()))
            .Where(s => s.Episodes.Count > 0)
            .ToList();

    private List<GraphSeason> FromLibrary(IReadOnlyList<LibrarySeason> library) =>
        library.Where(s => s.Number > 0 && s.Episodes.Count > 0)
            .OrderBy(s => s.Number)
            .Select(s =>
            {
                var online = _loaded.TryGetValue(s.Number, out var details)
                    ? details.Episodes.GroupBy(e => e.Number).ToDictionary(g => g.Key, g => g.First())
                    : null;
                return new GraphSeason(s.Number, s.Episodes
                    .OrderBy(e => e.Number)
                    .Select(e =>
                    {
                        var extra = online?.GetValueOrDefault(e.Number);
                        return WithRatings(new GraphEpisode(s.Number, e.Number, e.Name, null, 0, extra?.Overview, extra?.StillPath,
                            e.State, e.Progress, e.Hidden, e.RuntimeMin ?? extra?.RuntimeMin, e.AirDate, e.StatusText), extra);
                    })
                    .ToList());
            })
            .ToList();
}

/// <summary>
/// The hover card: what to say about the episode under the pointer, and its still frame, which is fetched only once
/// the pointer has rested on the cell for a moment, so sweeping across a thousand cells downloads nothing.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class EpisodeCardViewModel(Func<string, CancellationToken, Task<string?>> loadStill) : ObservableObject
{
    private static readonly TimeSpan StillDelay = TimeSpan.FromMilliseconds(250);

    private CancellationTokenSource? _still;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible), nameof(Title), nameof(Subtitle), nameof(Facts), nameof(HasFacts), nameof(Overview), nameof(HasOverview), nameof(RatingText), nameof(HasRating), nameof(Ratings), nameof(RatingNote), nameof(IsRatingEdited))]
    public partial GraphEpisode? Episode { get; private set; }

    [ObservableProperty]
    public partial string? StillLocalPath { get; private set; }

    public bool IsVisible => Episode is not null;

    public string Title => Episode?.Name ?? "";

    public string Subtitle => Episode?.Subtitle ?? "";

    public string Facts => Episode?.Facts ?? "";

    public bool HasFacts => Facts.Length > 0;

    public string RatingText => Episode?.RatingText ?? "";

    public bool HasRating => Episode?.Rating is not null;

    public bool IsRatingEdited => Episode?.IsEdited == true;

    /// <summary>Every rating of the episode, each with its source and where it came from.</summary>
    public IReadOnlyList<CardRating> Ratings => Episode is { Ratings: { } ratings } episode
        ? ratings.Select(r => new CardRating(r, CardRating.OriginOf(r, episode.ImdbFromFile))).ToList()
        : [];

    public string? RatingNote => Episode?.RatingNote;

    public string? Overview => Episode?.Overview;

    public bool HasOverview => !string.IsNullOrWhiteSpace(Episode?.Overview);

    /// <summary>Call on the UI thread. Null hides the card.</summary>
    public void Show(GraphEpisode? episode)
    {
        if (Equals(episode, Episode)) return;

        _still?.Cancel();
        _still = null;
        StillLocalPath = null;
        Episode = episode;
        if (episode?.StillPath is { } path) _ = LoadStillAsync(path);
    }

    private async Task LoadStillAsync(string path)
    {
        var source = _still = new CancellationTokenSource();
        try
        {
            await Task.Delay(StillDelay, source.Token);
            var local = await loadStill(path, source.Token); // resumes on the UI thread
            if (!source.IsCancellationRequested) StillLocalPath = local;
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>One source on the episode graph's picker.</summary>
public sealed partial class GridSourceOption(GridRatings value) : ObservableObject
{
    public GridRatings Value { get; } = value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    public partial bool IsAvailable { get; internal set; }

    [ObservableProperty]
    public partial bool IsSelected { get; internal set; }

    /// <summary>For Auto: the source its cells lead with ("IMDb pack"). Null for the other options.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial string? Leads { get; internal set; }

    public string Label => Leads is { } leads ? $"{LabelOf(Value)} ({leads})" : LabelOf(Value);

    internal static string LabelOf(GridRatings value) => value switch
    {
        GridRatings.Tmdb => "TMDB",
        GridRatings.Imdb => "IMDb",
        GridRatings.ImdbPack => "IMDb pack",
        _ => "Auto",
    };

    public string? Tip => (Value, IsAvailable) switch
    {
        (GridRatings.Auto, _) => "The source set first in Settings, with gaps filled from the other",
        (GridRatings.Tmdb, true) => null,
        (GridRatings.Tmdb, false) => "Add a TMDB key in Settings",
        (GridRatings.Imdb, true) => "IMDb ratings from OMDb",
        (GridRatings.Imdb, false) => "Add an OMDb key in Settings",
        (_, true) => "IMDb ratings downloaded to this PC",
        _ => "Download the IMDb pack in Settings",
    };
}

/// <summary>A rating on the hover card and where it came from: "TMDB API", "OMDb API", "IMDb pack" or "Edited".</summary>
public sealed record CardRating(RatingPick Pick, string Origin)
{
    public static string OriginOf(RatingPick rating, bool imdbFromFile) =>
        rating.IsEdited ? "Edited"
        : rating.Source == RatingSource.Tmdb ? "TMDB API"
        : imdbFromFile ? "IMDb pack"
        : "OMDb API";
}
