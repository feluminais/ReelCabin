using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What a results page lists: titles that match any of the filters, and for a person, their TMDB credits.</summary>
/// <param name="PersonId">TMDB's id of a person; 0 for a genre, decade or tag.</param>
public sealed record BrowseTarget(string Name, IReadOnlyList<TitleFilter> Filters, int PersonId = 0, bool Acting = false, bool Directing = false)
{
    public string? Department { get; init; }

    public bool UsePersonCredits { get; init; }

    /// <summary>The page is for what is online: its library part starts folded.</summary>
    public bool OnlineFirst { get; init; }

    /// <summary>Every movie or show TMDB has, for the filters of the page to narrow down.</summary>
    public static BrowseTarget Online(TitleKind kind) =>
        new(kind == TitleKind.Movie ? "Movies online" : "Shows online", [new TitleFilter(Kind: kind)]) { OnlineFirst = true };

    public static BrowseTarget Of(Facet facet) =>
        new(facet.Value, [facet.ToFilter()], facet.PersonId, facet.Kind == FacetKind.Actor, facet.Kind == FacetKind.Director)
        { UsePersonCredits = facet.PersonId > 0 && facet.Kind is FacetKind.Actor or FacetKind.Director };

    /// <summary>A person found online: everything they acted in or directed.</summary>
    public static BrowseTarget Of(PersonCandidate person) =>
        new(person.Name, [new TitleFilter(Actor: person.Name), new TitleFilter(Director: person.Name)], person.Id, true, true)
        { Department = person.Department, UsePersonCredits = true };

    public static BrowseTarget Filtered(string name, TitleFilter filter, int? personId = null, bool acting = false, bool directing = false) =>
        new(name, [filter], personId ?? 0, acting, directing);
}

/// <summary>The filters of a results page, for the next one to start with.</summary>
/// <param name="VoteSource">The source picked for the votes, as an index of the page's list. Null when none was picked.</param>
public sealed record BrowseFilters(FilterPicks Panel, string? MinimumVotes, string? MaximumVotes, int? VoteSource, bool MainOnly, bool SecondaryOnly);

/// <summary>
/// The page behind a genre, person, decade or tag picked in the search or on a title's page: library titles first, then the
/// watchlist, then what TMDB lists that is in neither. TMDB is asked with the page's filters, so a pick brings other titles.
/// </summary>
public sealed partial class BrowseViewModel : CardPageViewModel
{
    public const string LoadingNote = "Loading from TMDB…";
    public const string UnavailableNote = "TMDB didn't answer";
    public const string AddEntry = "Save";
    public const string LibraryHeader = "Library";
    public const string OthersHeader = "Online";
    public const string VoiceNote = "Voice-over";
    public const string DirectorNote = "Director";

    private static readonly (DiscoverOrder Order, string Label)[] Sorts =
    [
        (DiscoverOrder.Popular, "Most popular"), (DiscoverOrder.Newest, "Newest first"),
        (DiscoverOrder.Oldest, "Oldest first"), (DiscoverOrder.Rating, "Highest rated"),
    ];

    private readonly (DiscoverOrder Order, string Label)[] _sorts;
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
    private DiscoverQuery? _sent; // the newest question, answered or not
    private (DiscoverQuery Query, OnlineAnswer<IReadOnlyList<SearchCandidate>> Answer, DateTimeOffset At)? _discovered;
    private Found _found = Found.None;
    private readonly FilterBarViewModel _filter = new(showType: true, showDownloaded: true, showSeen: true);
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private Cards _cards = new([], [], null, FilterOptions.None);
    private int _sortIndex;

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
        IsItemsExpanded = !target.OnlineFirst;
        _sorts = IsPersonPage ? Sorts[1..] : Sorts; // a person's titles are few enough to list them all
        SortLabels = _sorts.Select(s => s.Label).ToList();
        _filter.Changed += ApplyPicks;
    }

    /// <summary>Completes when the TMDB part has arrived or failed.</summary>
    public Task CreditsTask => _creditsTask ?? Task.CompletedTask;

    public Task DiscoveryTask => _discoveryTask;

    private bool IsPersonPage => _target.Acting || _target.Directing;

    private DiscoverOrder Order => _sorts[_sortIndex].Order;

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
        get => new(_filter.Picks, _filter.MinimumVotesText, _filter.MaximumVotesText, _filter.PickedVoteSource, _filter.MainOnly, _filter.SecondaryOnly);
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            _filter.Picks = value.Panel;
            _filter.MinimumVotesText = value.MinimumVotes;
            _filter.MaximumVotesText = value.MaximumVotes;
            _filter.VoteSourceIndex = value.VoteSource ?? _filter.VoteSourceIndex;
            _filter.PickedVoteSource = value.VoteSource;
            _filter.MainOnly = value.MainOnly;
            _filter.SecondaryOnly = value.SecondaryOnly;
        }
    }

    public override IReadOnlyList<string> SortLabels { get; }

    public override int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (value < 0 || value >= SortLabels.Count || value == _sortIndex) return;

            _sortIndex = value;
            OnPropertyChanged();
            ApplyPicks();
        }
    }

    public override Task RefreshAsync()
    {
        if (_target.UsePersonCredits && _target.PersonId > 0 && _credits is null && _creditsTask is not { IsCompleted: false })
            _creditsTask = LoadCreditsAsync();
        var local = ReloadAsync();
        var generation = ++_discoveryGeneration;
        _discoveryTask = LoadDiscoveryAfterLocalAsync(local, generation);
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
            var parts = _target.Acting && credits?.Acting.Any(c => c.PartSize != PartSize.Unknown) == true;
            var visible = _s.VisibleRatings;
            var hasImdb = visible.Allows(RatingSource.Imdb, RatingPlace.Cards) && (cards.Library.Any(c => VotesFor(c, RatingSource.Imdb) > 0) || cards.Others.Any(c => VotesFor(c, RatingSource.Imdb) > 0));
            var hasTmdb = visible.Allows(RatingSource.Tmdb, RatingPlace.Cards) && (cards.Library.Any(c => VotesFor(c, RatingSource.Tmdb) > 0) || cards.Others.Any(c => VotesFor(c, RatingSource.Tmdb) > 0));
            _filter.OfferCredits(parts, IsPersonPage && hasImdb, IsPersonPage && hasTmdb, _s.LeadRating());
            IsLoaded = true;
            // With TMDB's answer kept, the merge right after this shows the page, so the online cards don't drop out
            // for a moment.
            if (KeptAnswer(Wanted()) is null) ApplyControls();
        });
    }

    /// <summary>
    /// What TMDB is to be asked for the page as it is filtered now. Null when there is nothing to ask: a person's credits
    /// list all their titles until a filter is about something the credits don't say, and TMDB can't list by some filters.
    /// </summary>
    private DiscoverQuery? Wanted()
    {
        var picks = _filter.Current with { Text = null, DownloadedOnly = false, Seen = null };
        if (_target.UsePersonCredits && !picks.NeedsFacts) return null;
        if ((_target.Filters.FirstOrDefault() ?? new TitleFilter()).And(picks) is not { } filter) return null;

        var query = new DiscoverQuery(filter, _target.PersonId > 0 ? _target.PersonId : null, _target.Acting, _target.Directing,
            IsPersonPage ? DiscoverOrder.Popular : Order);
        return query.CanAsk ? query : null;
    }

    // How long an answer with titles missing is kept before the next refresh asks again.
    private static readonly TimeSpan PartialAnswerAge = TimeSpan.FromMinutes(1);

    private OnlineAnswer<IReadOnlyList<SearchCandidate>>? KeptAnswer(DiscoverQuery? wanted) =>
        wanted is not null && _discovered is { } kept && kept.Query.Asks(wanted)
        && (kept.Answer.Problem is null || _s.Time.GetUtcNow() - kept.At < PartialAnswerAge)
            ? kept.Answer : null;

    // The cards at hand are filtered at once. TMDB is asked again only when the change is one it has to answer.
    private void ApplyPicks()
    {
        ApplyControls();
        if (!IsLoaded) return; // the first load asks

        var wanted = Wanted();
        if (wanted is null ? _sent is null : _sent?.Asks(wanted) == true) return;

        _discoveryTask = LoadDiscoveryAsync();
    }

    // TMDB is asked once for the same question: a library change (a title marked watched from here, a scan) merges the
    // answer kept from the first ask with the new local cards. A failed ask is asked again at the next refresh, and one
    // that left titles out at the first refresh a minute later.
    private Task LoadDiscoveryAsync()
    {
        var wanted = Wanted();
        var stopped = _sent is not null && wanted is null;
        _sent = wanted;
        if (wanted is null)
        {
            _discoveryQuery.Discard();
            if (stopped) Note = null;
            return Task.CompletedTask;
        }

        var kept = KeptAnswer(wanted);
        var askedAt = kept is null ? _s.Time.GetUtcNow() : _discovered!.Value.At;
        if (kept is null) Note = LoadingNote;
        var subjects = _cards.Library.Concat(_cards.Others).Select(card => card.Subject).OfType<FilterSubject>().ToList();
        return _discoveryQuery.RunAsync(async ct =>
        {
            var library = LibraryTitles();
            var saved = _s.Watchlist?.Entries() ?? [];
            var answer = kept ?? await _s.Search.DiscoverAsync(wanted, ct);
            // Online, any genre or keyword the library knows can be picked, whether or not a title listed here has it.
            var offered = answer.Value is { } candidates
                ? library.Select(FilterSubject.Of).Concat(saved.Select(FilterSubject.Of)).Where(s => s.Kind == (wanted.Filter.Kind ?? s.Kind))
                    .Concat(candidates.Select(FilterSubject.Of))
                : subjects;
            return new Discovery(answer, library, saved, FilterOptions.From(offered));
        }, discovery =>
        {
            _filter.Offer(discovery.Options);
            if (discovery.Answer.Value is { } found)
            {
                _discovered = (wanted, discovery.Answer, askedAt);
                _found = Merge(found, discovery);
            }

            Note = discovery.Answer.Problem is { } problem ? ProblemText.Line(problem, _s.Time)
                : _target.PersonId <= 0 && discovery.Answer.Value is { Count: 0 } &&
                    _target.Filters.Any(f => f.Director is not null || f.Actor is not null)
                    ? "No online titles for this person" : null;
            _known = PosterCards.Index([.. _cards.Library, .. _cards.Others, .. _found.Library, .. _found.Others]);
            ApplyControls();
        });
    }

    // The titles TMDB lists, as the cards of what this PC has of them: a library title (one stored without its genres was
    // not found by the page's own look), a saved one or neither.
    private Found Merge(IReadOnlyList<SearchCandidate> found, Discovery discovery)
    {
        var local = discovery.Library.Where(c => c.TmdbId is not null)
            .DistinctBy(c => (c.TmdbId, c.Kind)).ToDictionary(c => (c.TmdbId!.Value, c.Kind));
        var saved = discovery.Saved.Where(e => e.LibraryTitleId is null)
            .DistinctBy(e => (e.TmdbId, e.Kind)).ToDictionary(e => (e.TmdbId, e.Kind));
        var library = new List<PosterCardViewModel>();
        var others = new List<PosterCardViewModel>();
        foreach (var candidate in found.DistinctBy(c => (c.TmdbId, c.Kind)))
        {
            var key = (candidate.TmdbId, candidate.Kind);
            if (local.TryGetValue(key, out var title)) library.Add(Reuse(LibraryCard(title, note: null)));
            else others.Add(Reuse(saved.TryGetValue(key, out var entry) ? SavedCard(entry, note: null) : OnlineCard(candidate, note: null)));
        }

        return new Found(library, others, found.Select(c => (c.TmdbId, c.Kind)).ToHashSet());
    }

    private static (int TmdbId, TitleKind Kind)? KeyOf(PosterCardViewModel card) => card.Source switch
    {
        TitleCard { TmdbId: { } id } local => (id, local.Kind),
        WatchlistEntry saved => (saved.TmdbId, saved.Kind),
        SearchCandidate candidate => (candidate.TmdbId, candidate.Kind),
        _ => null,
    };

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

    /// <summary>What TMDB listed.</summary>
    /// <param name="Keys">Every title in the answer, those this PC has included.</param>
    private sealed record Found(IReadOnlyList<PosterCardViewModel> Library, IReadOnlyList<PosterCardViewModel> Others, IReadOnlySet<(int, TitleKind)> Keys)
    {
        public static Found None { get; } = new([], [], new HashSet<(int, TitleKind)>());
    }

    private void ApplyControls()
    {
        var filter = _filter.Current;
        var visible = filter.WithoutFacts();
        // TMDB's word for what a card can't say itself. An answer to other picks says nothing of these.
        var confirmed = Wanted() is { } wanted && _discovered is { } answered && SameFacts(answered.Query.Filter, wanted.Filter) ? _found.Keys : Found.None.Keys;
        var byPart = _filter.ShowPartFilters && (_filter.MainOnly || _filter.SecondaryOnly);

        bool Matches(PosterCardViewModel card) => card.Subject is { } subject
            && (filter.Matches(subject) || (KeyOf(card) is { } key && confirmed.Contains(key) && visible.Matches(subject)));

        bool MatchesRole(PosterCardViewModel card) =>
            KeyOf(card) is { } title && _cards.Acting?.GetValueOrDefault(title) is { } credit
                && ((_filter.MainOnly && credit.PartSize == PartSize.Main) || (_filter.SecondaryOnly && credit.PartSize == PartSize.Secondary));

        IReadOnlyList<PosterCardViewModel> Display(IEnumerable<PosterCardViewModel> cards)
        {
            var matches = cards.Where(Matches);
            if (byPart) matches = matches.Where(MatchesRole);
            if (_filter.HasVoteRange && _filter.VoteError is null)
                matches = matches.Where(c => Rating(c) is > 0 && _filter.VotesMatch(VotesFor(c, RatingSource.Imdb), VotesFor(c, RatingSource.Tmdb)));
            return Order switch
            {
                DiscoverOrder.Newest => matches.OrderByDescending(c => Year(c)).ToList(),
                DiscoverOrder.Oldest => matches.OrderBy(c => Year(c) ?? int.MaxValue).ToList(),
                DiscoverOrder.Rating => matches.OrderByDescending(c => Rating(c)).ThenByDescending(c => Year(c)).ToList(),
                // Votes stand in for the popularity of a title of this PC's. The two don't compare, so its saved titles go first.
                _ => matches.OrderBy(c => c.Source is SearchCandidate).ThenByDescending(Popularity).ThenByDescending(c => Year(c)).ToList(),
            };
        }

        var held = _cards.Library.Concat(_cards.Others).Select(KeyOf).OfType<(int, TitleKind)>().ToHashSet();
        bool IsNew(PosterCardViewModel card) => KeyOf(card) is { } key && !held.Contains(key);
        var library = Display(_cards.Library.Concat(_found.Library.Where(IsNew)));
        var others = Display(_cards.Others.Concat(_found.Others.Where(IsNew)));
        if (IsActorPage)
        {
            Show(library, others.Where(c => c.Source is not WatchlistEntry).ToList(),
                watchlist: others.Where(c => c.Source is WatchlistEntry).ToList());
        }
        else Show(library, others);
    }

    private static bool SameFacts(TitleFilter one, TitleFilter two) =>
        (one.Genre, one.Actor, one.Director, one.Runtime, one.Language) == (two.Genre, two.Actor, two.Director, two.Runtime, two.Language)
        && one.Tags.SequenceEqual(two.Tags);

    private static double Popularity(PosterCardViewModel card) => card.Source is SearchCandidate online ? online.Popularity
        : Math.Max(VotesFor(card, RatingSource.Imdb), VotesFor(card, RatingSource.Tmdb));

    private static int? Year(PosterCardViewModel card) => card.Source is SearchCandidate online ? online.Year : card.Subject?.Year;

    private static double? Rating(PosterCardViewModel card) => card.Source is SearchCandidate online ? online.Rating : card.Subject?.Rating;

    private static int VotesFor(PosterCardViewModel card, RatingSource source) => card.Source switch
    {
        TitleCard local => source == RatingSource.Imdb ? local.ImdbVotes : local.TmdbVotes,
        WatchlistEntry saved => source == RatingSource.Imdb ? saved.ImdbVotes : saved.TmdbVotes,
        SearchCandidate online => source == RatingSource.Imdb ? online.ImdbVotes : online.VoteCount,
        _ => 0,
    };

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
            .Limit(_s.VisibleRatings, RatingPlace.Cards);
        if (_menu is { } menu) card.Menu = () => menu.ForCard(card, this);
        return card;
    }

    private PosterCardViewModel SavedCard(WatchlistEntry entry, string? note)
    {
        var card = PosterCardViewModel.For(entry, _s.Posters, _ => _openOnline(entry.TmdbId, entry.Kind), _ => { }, listed: !IsActorPage, note: note)
            .Limit(_s.VisibleRatings, RatingPlace.Cards);
        card.PrepareSearchResult(_s.Search, _s.VisibleRatings, _s.ShowSeriesEpisodeCounts);
        card.Menu = () =>
        [
            OpenEntry(entry.TmdbId, entry.Kind),
            MenuEntry.Separator,
            new MenuEntry(WatchlistViewModel.RemoveEntry,
                () => _s.Watchlist is { } watchlist ? WatchlistViewModel.RemoveAsync(watchlist, _s.Hub, _s.Notice, [card]) : Task.CompletedTask),
        ];
        return card;
    }

    private PosterCardViewModel OnlineCard(SearchCandidate candidate, string? note)
    {
        var card = PosterCardViewModel.For(candidate, _s.Posters, _ => _openOnline(candidate.TmdbId, candidate.Kind), note)
            .Limit(_s.VisibleRatings, RatingPlace.Cards);
        card.PrepareSearchResult(_s.Search, _s.VisibleRatings, _s.ShowSeriesEpisodeCounts);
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
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't update Saved: {e.Message}");
        }
    }
}
