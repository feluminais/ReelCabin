using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What a results page lists: titles that match any of the filters, and for a person, their TMDB credits.</summary>
/// <param name="PersonId">TMDB's id of a person; 0 for a genre or decade.</param>
public sealed record BrowseTarget(string Name, IReadOnlyList<TitleFilter> Filters, int PersonId = 0, bool Acting = false, bool Directing = false)
{
    public string? Department { get; init; }

    public bool UsePersonCredits { get; init; }

    public static BrowseTarget Of(Facet facet) =>
        new(facet.Value, [facet.ToFilter()], facet.PersonId, facet.Kind == FacetKind.Actor, facet.Kind == FacetKind.Director)
        { UsePersonCredits = facet.PersonId > 0 && facet.Kind is FacetKind.Actor or FacetKind.Director };

    /// <summary>A person found online: everything they acted in or directed.</summary>
    public static BrowseTarget Of(PersonCandidate person) =>
        new(person.Name, [new TitleFilter(Actor: person.Name), new TitleFilter(Director: person.Name)], person.Id, true, true)
        { Department = person.Department, UsePersonCredits = true };

    public static BrowseTarget Filtered(string name, TitleFilter filter, int? personId, bool acting, bool directing) =>
        new(name, [filter], personId ?? 0, acting, directing);
}

/// <summary>The filters of a results page, for the next one to start with.</summary>
/// <param name="VoteSource">The source picked for the votes, as an index of the page's list. Null when none was picked.</param>
public sealed record BrowseFilters(FilterPicks Panel, double VoteThresholdIndex, int? VoteSource, bool VoiceOnly, bool OnScreenOnly,
    bool MainOnly, bool SecondaryOnly);

/// <summary>
/// The page behind a genre, person or decade picked in the search: library titles first, then the watchlist, then, for a
/// person, what TMDB lists that is in neither.
/// </summary>
public sealed partial class BrowseViewModel : CardPageViewModel
{
    public const string LoadingNote = "Loading from TMDB…";
    public const string UnavailableNote = "TMDB didn't answer";
    public const string AddEntry = "Add to Watchlist";
    public const string LibraryHeader = "Library";
    public const string OthersHeader = "Online";
    public const string VoiceNote = "Voice-over";
    public const string DirectorNote = "Director";

    private static readonly string[] Sorts = ["Newest first", "Oldest first", "Highest rated"];
    private const int DefaultMinimumVotes = 20;
    private static readonly int[] VoteThresholds = [0, 10, 20, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 50000, 100000];

    private readonly BrowseTarget _target;
    private readonly TitleServices _s;
    private readonly CardMenu? _menu;
    private readonly Action<int> _openTitle;
    private readonly Action<int, TitleKind> _openOnline;
    private readonly BackgroundQuery _query;
    private readonly BackgroundQuery _discoveryQuery;
    private PersonCredits? _credits;
    private Task? _creditsTask;
    private Task _discoveryTask = Task.CompletedTask;
    private int _discoveryGeneration;
    private OnlineAnswer<IReadOnlyList<SearchCandidate>>? _discovered;
    private readonly FilterBarViewModel _filter = new(showType: true, showDownloaded: true, showSeen: true);
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private Cards _cards = new([], [], null, FilterOptions.None);
    private int _sortIndex;
    private int _voteSourceIndex = 1;
    private int? _pickedVoteSource;

    [ObservableProperty]
    public partial bool ShowRoleFilters { get; private set; }

    /// <summary>TMDB says how big some of the person's parts are.</summary>
    [ObservableProperty]
    public partial bool ShowPartFilters { get; private set; }

    [ObservableProperty]
    public partial bool ShowVoteFilter { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoteFilterLabel))]
    public partial bool ShowVoteSourcePicker { get; private set; }

    public IReadOnlyList<string> VoteSourceLabels { get; } = ["IMDb", "TMDB"];

    public int VoteSourceIndex
    {
        get => _voteSourceIndex;
        set
        {
            if (value is < 0 or > 1 || value == _voteSourceIndex) return;

            _voteSourceIndex = value;
            _pickedVoteSource = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VoteFilterLabel));
            ApplyControls();
        }
    }

    private RatingSource ActiveVoteSource => _voteSourceIndex == 0 ? RatingSource.Imdb : RatingSource.Tmdb;

    public string VoteFilterLabel => ShowVoteSourcePicker ? "Min. votes" : ActiveVoteSource == RatingSource.Imdb ? "Min. IMDb votes" : "Min. TMDB votes";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimumVotesText))]
    public partial double VoteThresholdIndex { get; set; } = Array.IndexOf(VoteThresholds, DefaultMinimumVotes);

    public static double LastVoteThresholdIndex => VoteThresholds.Length - 1;

    private int MinimumVotes => VoteThresholds[Math.Clamp((int)Math.Round(VoteThresholdIndex), 0, VoteThresholds.Length - 1)];

    public string MinimumVotesText => MinimumVotes == 0 ? "Any" : MinimumVotes.ToString("N0", CultureInfo.CurrentCulture);

    partial void OnVoteThresholdIndexChanged(double value) => ApplyControls();

    [ObservableProperty]
    public partial bool VoiceOnly { get; set; }

    [ObservableProperty]
    public partial bool OnScreenOnly { get; set; }

    partial void OnVoiceOnlyChanged(bool value) => ApplyControls();

    partial void OnOnScreenOnlyChanged(bool value) => ApplyControls();

    [ObservableProperty]
    public partial bool MainOnly { get; set; }

    [ObservableProperty]
    public partial bool SecondaryOnly { get; set; }

    partial void OnMainOnlyChanged(bool value) => ApplyControls();

    partial void OnSecondaryOnlyChanged(bool value) => ApplyControls();

    public BrowseViewModel(
        BrowseTarget target, TitleServices services, CardMenu? menu, Action<int> openTitle, Action<int, TitleKind> openOnline,
        Action back)
        : base(target.Name, back: back)
    {
        _target = target;
        _s = services;
        _menu = menu;
        _openTitle = openTitle;
        _openOnline = openOnline;
        _query = new BackgroundQuery(services.Hub, "the results", NoteLoadFailed);
        _discoveryQuery = new BackgroundQuery(services.Hub, "online discovery", NoteLoadFailed);
        ItemsHeader = LibraryHeader;
        MoreHeader = OthersHeader;
        _filter.Changed += ApplyControls;
    }

    /// <summary>Completes when the TMDB part has arrived or failed.</summary>
    public Task CreditsTask => _creditsTask ?? Task.CompletedTask;

    public Task DiscoveryTask => _discoveryTask;

    private bool IsActorPage => _target.Acting && (!_target.Directing || _target.Department == "Acting");

    public override string? ContextLabel => (_target.Acting, _target.Directing, _target.Department) switch
    {
        (true, false, _) or (true, true, "Acting") => "Actor",
        (false, true, _) or (true, true, "Directing") => "Director",
        (true, true, _) => "Filmography",
        _ => null,
    };

    public override FilterBarViewModel Filter => _filter;

    /// <summary>Every filter of the page, those it doesn't show included, so they reach a later page that does.</summary>
    public BrowseFilters Filters
    {
        get => new(_filter.Picks, VoteThresholdIndex, _pickedVoteSource, VoiceOnly, OnScreenOnly, MainOnly, SecondaryOnly);
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            _filter.Picks = value.Panel;
            VoteThresholdIndex = value.VoteThresholdIndex;
            VoteSourceIndex = value.VoteSource ?? _voteSourceIndex;
            _pickedVoteSource = value.VoteSource;
            VoiceOnly = value.VoiceOnly;
            OnScreenOnly = value.OnScreenOnly;
            MainOnly = value.MainOnly;
            SecondaryOnly = value.SecondaryOnly;
        }
    }

    public override IReadOnlyList<string> SortLabels => _target.Acting || _target.Directing ? Sorts : [];

    public override int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (value < 0 || value >= SortLabels.Count || value == _sortIndex) return;

            _sortIndex = value;
            OnPropertyChanged();
            ApplyControls();
        }
    }

    public override Task RefreshAsync()
    {
        if (_target.UsePersonCredits && _target.PersonId > 0 && _credits is null && _creditsTask is not { IsCompleted: false })
            _creditsTask = LoadCreditsAsync();
        var local = ReloadAsync();
        var generation = ++_discoveryGeneration;
        _discoveryTask = _target.UsePersonCredits ? Task.CompletedTask : LoadDiscoveryAfterLocalAsync(local, generation);
        return local;
    }

    private async Task LoadDiscoveryAfterLocalAsync(Task local, int generation)
    {
        await local;
        if (generation == _discoveryGeneration) await LoadDiscoveryAsync();
    }

    private Task ReloadAsync()
    {
        _discoveryQuery.Discard();
        var known = _known;
        var credits = _credits;
        return _query.RunAsync(() => Load(known, credits), cards =>
        {
            _filter.Offer(cards.Options);
            // The online cards stay known, so the merge of a kept TMDB answer shows the same cards again.
            _known = PosterCards.Index([.. _known.Values, .. cards.Library, .. cards.Others]);
            _cards = cards;
            ShowRoleFilters = _target.Acting && credits?.Acting.Any(c => c.IsVoice || c.IsOnScreen) == true;
            ShowPartFilters = _target.Acting && credits?.Acting.Any(c => c.PartSize != PartSize.Unknown) == true;
            var visible = _s.VisibleRatings;
            var hasImdb = visible.Imdb && (cards.Library.Any(c => VotesFor(c, RatingSource.Imdb) > 0) || cards.Others.Any(c => VotesFor(c, RatingSource.Imdb) > 0));
            var hasTmdb = visible.Tmdb && (cards.Library.Any(c => VotesFor(c, RatingSource.Tmdb) > 0) || cards.Others.Any(c => VotesFor(c, RatingSource.Tmdb) > 0));
            ShowVoteFilter = HasSort && (hasImdb || hasTmdb);
            ShowVoteSourcePicker = ShowVoteFilter && hasImdb && hasTmdb;
            var preferred = (hasImdb, hasTmdb) switch
            {
                (true, false) => 0,
                (false, true) => 1,
                (true, true) => _pickedVoteSource ?? (_s.LeadRating() == RatingSource.Imdb ? 0 : 1),
                _ => _voteSourceIndex,
            };
            if (preferred != _voteSourceIndex)
            {
                _voteSourceIndex = preferred;
                OnPropertyChanged(nameof(VoteSourceIndex));
                OnPropertyChanged(nameof(VoteFilterLabel));
            }
            IsLoaded = true;
            // With TMDB's answer kept, the merge right after this shows the page, so the online cards don't drop out
            // for a moment.
            if (_discovered is null || _target.UsePersonCredits) ApplyControls();
        });
    }

    // TMDB is asked once per page: a library change (a title marked watched from here, a scan) merges the answer kept
    // from the first ask into the new local cards. A failed ask is asked again at the next refresh.
    private Task LoadDiscoveryAsync()
    {
        var kept = _discovered;
        if (kept is null) Note = LoadingNote;
        var subjects = _cards.Library.Concat(_cards.Others).Select(card => card.Subject).OfType<FilterSubject>().ToList();
        return _discoveryQuery.RunAsync(async ct =>
        {
            var library = LibraryTitles();
            var saved = _s.Watchlist?.Entries() ?? [];
            var filter = _target.Filters.FirstOrDefault() ?? new TitleFilter();
            var answer = kept ?? await _s.Search.DiscoverAsync(filter, _target.PersonId > 0 ? _target.PersonId : null,
                _target.Acting, _target.Directing, ct);
            IEnumerable<FilterSubject> onlineSubjects = answer.Value is { } candidates
                ? candidates.Select(FilterSubject.Of)
                : [];
            return new Discovery(answer, library, saved, FilterOptions.From(subjects.Concat(onlineSubjects)));
        }, discovery =>
        {
            _filter.Offer(discovery.Options);
            if (discovery.Answer.Value is { } found)
            {
                _discovered = discovery.Answer;
                var displayed = _cards.Library.Concat(_cards.Others).Select(card => card.Source switch
                {
                    TitleCard { TmdbId: { } id } local => ((int, TitleKind)?)(id, local.Kind),
                    WatchlistEntry saved => (saved.TmdbId, saved.Kind),
                    SearchCandidate candidate => (candidate.TmdbId, candidate.Kind),
                    _ => null,
                }).OfType<(int, TitleKind)>().ToHashSet();
                var local = discovery.Library.Where(c => c.TmdbId is not null)
                    .DistinctBy(c => (c.TmdbId, c.Kind)).ToDictionary(c => (c.TmdbId!.Value, c.Kind));
                var saved = discovery.Saved.Where(e => e.LibraryTitleId is null)
                    .DistinctBy(e => (e.TmdbId, e.Kind)).ToDictionary(e => (e.TmdbId, e.Kind));
                var extraLibrary = new List<PosterCardViewModel>();
                var extraOthers = new List<PosterCardViewModel>();
                foreach (var candidate in found)
                {
                    var key = (candidate.TmdbId, candidate.Kind);
                    if (!displayed.Add(key)) continue;
                    if (local.TryGetValue(key, out var title)) extraLibrary.Add(Reuse(LibraryCard(title, note: null)));
                    else if (saved.TryGetValue(key, out var entry)) extraOthers.Add(Reuse(SavedCard(entry, note: null)));
                    else extraOthers.Add(Reuse(OnlineCard(candidate, note: null)));
                }

                _cards = _cards with
                {
                    Library = [.. _cards.Library, .. extraLibrary],
                    Others = [.. _cards.Others, .. extraOthers],
                    Options = discovery.Options,
                };
            }

            Note = discovery.Answer.Problem is { } problem ? ProblemText.Line(problem, _s.Time)
                : _target.PersonId <= 0 && discovery.Answer.Value is { Count: 0 } &&
                    _target.Filters.Any(f => f.Director is not null || f.Actor is not null)
                    ? "No online titles for this person" : null;
            _known = PosterCards.Index([.. _cards.Library, .. _cards.Others]);
            ApplyControls();
        });
    }

    // The card shown before for the same record, so a list that didn't change keeps its cards.
    private PosterCardViewModel Reuse(PosterCardViewModel card) =>
        _known.TryGetValue(card.Key, out var old) && old.Source.Equals(card.Source) ? old : card;

    private async Task LoadCreditsAsync()
    {
        Note = LoadingNote;
        try
        {
            // On the thread pool: counting the request writes to the database before anything is awaited.
            var asked = await Task.Run(() => _s.Search.GetPersonCreditsAsync(_target.PersonId, CancellationToken.None));
            if (asked.Value is not { } credits)
            {
                // The next refresh tries again.
                Note = asked.Problem is { } problem ? ProblemText.Line(problem, _s.Time) : UnavailableNote;
                return;
            }

            _credits = new PersonCredits(_target.Acting ? credits.Acting : [], _target.Directing ? credits.Directing : []);
            Note = null;
            await ReloadAsync();
        }
        catch (Exception e)
        {
            Note = UnavailableNote;
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't load {_target.Name}'s titles: {e.Message}");
        }
    }

    private sealed record Discovery(OnlineAnswer<IReadOnlyList<SearchCandidate>> Answer,
        IReadOnlyList<TitleCard> Library, IReadOnlyList<WatchlistEntry> Saved, FilterOptions Options);

    private sealed record Cards(List<PosterCardViewModel> Library, List<PosterCardViewModel> Others,
        IReadOnlyDictionary<(int, TitleKind), SearchCandidate>? Acting, FilterOptions Options);

    private void ApplyControls()
    {
        var filter = _filter.Current;
        if (!HasSort)
        {
            Show(_cards.Library.Where(card => card.Subject is { } s && filter.Matches(s)).ToList(),
                _cards.Others.Where(card => card.Subject is { } s && filter.Matches(s)).ToList());
            return;
        }

        var byRole = ShowRoleFilters && (VoiceOnly || OnScreenOnly);
        var byPart = ShowPartFilters && (MainOnly || SecondaryOnly);

        // Boxes of one pair add up. The two pairs narrow each other.
        bool MatchesRole(PosterCardViewModel card)
        {
            var key = card.Source switch
            {
                TitleCard { TmdbId: { } id } local => (id, local.Kind),
                WatchlistEntry saved => (saved.TmdbId, saved.Kind),
                SearchCandidate online => (online.TmdbId, online.Kind),
                _ => ((int, TitleKind)?)null,
            };
            return key is { } title && _cards.Acting?.GetValueOrDefault(title) is { } credit
                && (!byRole || (VoiceOnly && credit.IsVoice) || (OnScreenOnly && credit.IsOnScreen))
                && (!byPart || (MainOnly && credit.PartSize == PartSize.Main) || (SecondaryOnly && credit.PartSize == PartSize.Secondary));
        }

        IReadOnlyList<PosterCardViewModel> Display(List<PosterCardViewModel> cards)
        {
            var matches = cards.Where(card => card.Subject is { } s && filter.Matches(s));
            if (byRole || byPart) matches = matches.Where(MatchesRole);
            if (ShowVoteFilter && MinimumVotes > 0) matches = matches.Where(c => Rating(c) is > 0 && KnownVotes(c, ActiveVoteSource) >= MinimumVotes);
            return SortIndex switch
            {
                1 => matches.OrderBy(c => Year(c) ?? int.MaxValue).ToList(),
                2 => matches.OrderByDescending(c => Rating(c)).ThenByDescending(c => Year(c)).ToList(),
                _ => matches.OrderByDescending(c => Year(c)).ToList(),
            };
        }

        var others = Display(_cards.Others);
        if (IsActorPage)
        {
            Show(Display(_cards.Library), others.Where(c => c.Source is not WatchlistEntry).ToList(),
                watchlist: others.Where(c => c.Source is WatchlistEntry).ToList());
        }
        else Show(Display(_cards.Library), others);
    }

    private static int? Year(PosterCardViewModel card) => card.Source is SearchCandidate online ? online.Year : card.Subject?.Year;

    private static double? Rating(PosterCardViewModel card) => card.Source is SearchCandidate online ? online.Rating : card.Subject?.Rating;

    private static int VotesFor(PosterCardViewModel card, RatingSource source) => card.Source switch
    {
        TitleCard local => source == RatingSource.Imdb ? local.ImdbVotes : local.TmdbVotes,
        WatchlistEntry saved => source == RatingSource.Imdb ? saved.ImdbVotes : saved.TmdbVotes,
        SearchCandidate online => source == RatingSource.Imdb ? online.ImdbVotes : online.VoteCount,
        _ => 0,
    };

    // TMDB's lists carry no IMDb counts, so most online titles have none. Such a title is judged by the count it has:
    // a missing one taken for zero would hide them all.
    private static int KnownVotes(PosterCardViewModel card, RatingSource source) => VotesFor(card, source) is > 0 and var votes
        ? votes
        : VotesFor(card, source == RatingSource.Imdb ? RatingSource.Tmdb : RatingSource.Imdb);

    // Thread pool. A person's page lists the library's titles apart from the others: those the filters find (their
    // names among the first-billed) and those their TMDB credits name.
    private Cards Load(
        IReadOnlyDictionary<string, PosterCardViewModel> known, PersonCredits? credits)
    {
        bool Matches(FilterSubject subject) => _target.Filters.Any(f => f.Matches(subject));

        var acting = credits?.Acting.DistinctBy(c => (c.TmdbId, c.Kind)).ToDictionary(c => (c.TmdbId, c.Kind));
        var titles = (credits?.Acting ?? []).Concat(credits?.Directing ?? []).DistinctBy(c => (c.TmdbId, c.Kind)).ToList();
        var credited = titles.ToDictionary(c => (c.TmdbId, c.Kind));
        SearchCandidate? Credit(int? tmdbId, TitleKind kind) => tmdbId is { } id ? credited.GetValueOrDefault((id, kind)) : null;

        var notes = new Dictionary<(int, TitleKind), string>();
        foreach (var c in credits?.Acting ?? [])
        {
            if (c.IsVoice) notes[(c.TmdbId, c.Kind)] = VoiceNote;
        }

        if (_target.Acting && _target.Directing && credits is not null)
        {
            foreach (var c in credits.Directing.Where(c => acting?.ContainsKey((c.TmdbId, c.Kind)) != true))
                notes[(c.TmdbId, c.Kind)] = DirectorNote;
        }

        var library = LibraryTitles();
        var cards = PosterCards.Build(
            library.Where(c => Matches(FilterSubject.Of(c)) || Credit(c.TmdbId, c.Kind) is not null).OrderByDescending(c => c.Year ?? 0).ToList(),
            known, title =>
            {
                var credit = Credit(title.TmdbId, title.Kind);
                if (title.TmdbVotes == 0 && credit?.VoteCount is > 0) title = title with { TmdbVotes = credit.VoteCount };
                return LibraryCard(title, title.TmdbId is { } id ? notes.GetValueOrDefault((id, title.Kind)) : null);
            });

        var saved = _s.Watchlist?.Entries() ?? [];
        var others = PosterCards.Build(
            saved.Where(e => e.LibraryTitleId is null && (Matches(FilterSubject.Of(e)) || Credit(e.TmdbId, e.Kind) is not null)).ToList(),
            known, entry =>
            {
                var credit = Credit(entry.TmdbId, entry.Kind);
                if (entry.TmdbVotes == 0 && credit?.VoteCount is > 0) entry = entry with { TmdbVotes = credit.VoteCount };
                return SavedCard(entry, notes.GetValueOrDefault((entry.TmdbId, entry.Kind)));
            });
        if (credits is null)
            return new Cards(cards, others, null, FilterOptions.From(cards.Concat(others).Select(card => card.Subject).OfType<FilterSubject>()));

        var held = library.Where(c => c.TmdbId is not null).Select(c => (c.TmdbId!.Value, c.Kind))
            .Concat(saved.Select(e => (e.TmdbId, e.Kind)))
            .ToHashSet();
        others.AddRange(PosterCards.Build(titles.Where(c => !held.Contains((c.TmdbId, c.Kind))).ToList(), known,
            candidate => OnlineCard(candidate, notes.GetValueOrDefault((candidate.TmdbId, candidate.Kind)))));
        return new Cards(cards, others, acting, FilterOptions.From(cards.Concat(others).Select(card => card.Subject).OfType<FilterSubject>()));
    }

    private IReadOnlyList<TitleCard> LibraryTitles() => _s.Library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false)
        .Concat(_s.Library.Titles(TitleKind.Show, TitleSort.Name, includeHidden: false))
        .ToList();

    private PosterCardViewModel LibraryCard(TitleCard title, string? note)
    {
        var card = PosterCardViewModel.For(title, _s.Posters, c => _openTitle(c.TitleId), waiting: _s.Hub.Current.IdentificationPause, note: note)
            .Limit(_s.VisibleRatings);
        if (_menu is { } menu) card.Menu = () => menu.ForCard(card, this);
        return card;
    }

    private PosterCardViewModel SavedCard(WatchlistEntry entry, string? note)
    {
        var card = PosterCardViewModel.For(entry, _s.Posters, _ => _openOnline(entry.TmdbId, entry.Kind), _ => { }, listed: !IsActorPage, note: note)
            .Limit(_s.VisibleRatings);
        card.Menu = () =>
        [
            OpenEntry(entry.TmdbId, entry.Kind),
            MenuEntry.Separator,
            new MenuEntry(WatchlistViewModel.RemoveEntry, () => ChangeWatchlistAsync(list =>
            {
                list.Remove(entry.TmdbId, entry.Kind);
                return Task.CompletedTask;
            })),
        ];
        return card;
    }

    private PosterCardViewModel OnlineCard(SearchCandidate candidate, string? note)
    {
        var card = PosterCardViewModel.For(candidate, _s.Posters, _ => _openOnline(candidate.TmdbId, candidate.Kind), note)
            .Limit(_s.VisibleRatings);
        card.Menu = () => _s.Watchlist is null
            ? [OpenEntry(candidate.TmdbId, candidate.Kind)]
            :
            [
                OpenEntry(candidate.TmdbId, candidate.Kind),
                MenuEntry.Separator,
                new MenuEntry(AddEntry,
                    () => ChangeWatchlistAsync(list => list.AddAsync(candidate.TmdbId, candidate.Kind, CancellationToken.None))),
            ];
        return card;
    }

    private MenuEntry OpenEntry(int tmdbId, TitleKind kind) => new("Open", () =>
    {
        _openOnline(tmdbId, kind);
        return Task.CompletedTask;
    });

    // The library's change event reloads the page.
    private async Task ChangeWatchlistAsync(Func<IWatchlist, Task> change)
    {
        if (_s.Watchlist is not { } watchlist) return;

        try
        {
            await Task.Run(() => change(watchlist));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't change the watchlist: {e.Message}");
        }
    }
}
