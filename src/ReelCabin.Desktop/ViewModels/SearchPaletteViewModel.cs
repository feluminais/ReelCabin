using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Controls;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What a palette choice can ask the shell to do. All but <see cref="Rescan"/> run on the UI thread and return at once.</summary>
/// <param name="OpenTitle">Opens a library title's page.</param>
/// <param name="OpenOnlineTitle">Opens the page of a TMDB title that is not in the library.</param>
/// <param name="Rescan">Rescans every enabled folder. The task never throws.</param>
/// <param name="ShowHidden">Shows the grid with "Show hidden" on.</param>
/// <param name="Browse">Opens the results page of a genre, person or decade. Null leaves those out of the palette.</param>
/// <param name="FindOthers">The groups and videos of the Other media page that a text finds.</param>
public sealed record PaletteActions(
    Action<int> OpenTitle,
    Action<int, TitleKind> OpenOnlineTitle,
    Action OpenSettings,
    Func<Task> Rescan,
    Action ShowHidden,
    Action<BrowseTarget>? Browse = null,
    Func<string, IReadOnlyList<OtherMediaHit>>? FindOthers = null);

public enum PaletteRowKind { Header, Note, Item }

public enum PaletteFilterKind { Director, Year, Years }

public sealed partial class PaletteFilterChip(
    PaletteFilterKind kind, string value, int? personId, bool acting, bool directing, Action remove) : ObservableObject
{
    public PaletteFilterKind Kind { get; } = kind;

    public string Value { get; } = value;

    public int? PersonId { get; } = personId;

    public bool Acting { get; } = acting;

    public bool Directing { get; } = directing;

    public string Label => Kind switch
    {
        PaletteFilterKind.Director => "Director",
        PaletteFilterKind.Year => "Year",
        _ => "Years",
    };

    public string Text => Kind == PaletteFilterKind.Years
        ? $"{Label}: {Value.Replace(' ', '–')}"
        : $"{Label}: {Value}";

    [RelayCommand]
    private void Remove() => remove();
}

/// <summary>
/// The palette's sections, in the order they come when they answer the text equally well. <see cref="Movies"/> and
/// <see cref="Shows"/> hold the library's titles and always come first.
/// </summary>
public enum PaletteSection { Movies, Shows, OtherMedia, OnlineMovies, OnlineShows, People, Genres, Decades, Collections, Studios, Countries, Keywords, Archive }

/// <summary>
/// One line of the palette: a group header ("Library"), a note that cannot be chosen ("Offline"), or a choice.
/// <see cref="Key"/> names what the row stands for, so the selection can stay on it when the list is rebuilt.
/// </summary>
public sealed partial class PaletteRow(string key, string text, string? detail, PaletteRowKind kind, Action? open) : ObservableObject
{
    public string Key { get; } = key;

    public string Text { get; } = text;

    /// <summary>The year, type and rating of a title. Null for everything else.</summary>
    private string? _detail = detail;
    public string? Detail
    {
        get => _detail;
        internal set
        {
            if (!SetProperty(ref _detail, value)) return;
            OnPropertyChanged(nameof(HasDetail));
            OnPropertyChanged(nameof(HasDetailBelow));
            OnPropertyChanged(nameof(HasDetailAtEnd));
        }
    }

    public bool HasDetail => Detail is not null;

    public bool IsHeader => kind == PaletteRowKind.Header;

    public bool IsNote => kind == PaletteRowKind.Note;

    public bool IsSelectable => kind == PaletteRowKind.Item;

    /// <summary>A title's poster, found while the row is on screen. Null for everything else.</summary>
    public PosterCardViewModel? Poster { get; init; }

    public bool HasPoster => Poster is not null;

    /// <summary>The detail of a title goes under its name, beside the poster. Any other stands at the row's end.</summary>
    public bool HasDetailBelow => HasDetail && HasPoster;

    public bool HasDetailAtEnd => HasDetail && !HasPoster;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Open() => open?.Invoke();
}

/// <summary>
/// The Ctrl+F palette. One box: text searches the library (a result per keystroke, never the network) and, after a
/// 300 ms typing pause, TMDB. A leading <c>&gt;</c> lists commands instead. Every keystroke cancels the search in
/// flight and a late answer is dropped. The library part asks <see cref="ILibrary.SearchLocal"/> directly: the
/// search service's <c>SearchAsync</c> waits for TMDB, so it is only called once the pause has passed. A viewer's library
/// is a server away, so for a viewer nothing goes out until the pause. Then both go at once, each filling its own group,
/// so library hits still don't wait for TMDB.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class SearchPaletteViewModel : ObservableObject
{
    public const string MoviesHeader = "Movies";
    public const string ShowsHeader = "Shows";
    public const string OtherMediaHeader = "Other media";
    public const string OnlineMoviesHeader = "Online movies";
    public const string OnlineShowsHeader = "Online shows";
    public const string PeopleHeader = "People";
    public const string GenresHeader = "Genres";
    public const string DecadesHeader = "Decades";
    public const int MaxFacets = 20;
    public const string OnlineHeader = "Online";
    public const string LibraryTag = "Library";
    public const string DefaultPlaceholder = "Search movies, shows, people, genres, decades, or > for commands";

    /// <summary>How many choices a section lists before its "Show more".</summary>
    public const int SectionSize = 4;
    public const string CommandsHeader = "Commands";
    public const string RecentHeader = "Recent";
    public const string OfflineNote = "Offline";
    public const string NoKeyChoice = "Add a TMDB or OMDb key";
    public const string ServerNoKeyNote = "This library has no TMDB or OMDb key";
    public const string SearchingNote = "Searching…";
    public const string NoMatches = "No matches";
    public const string NoCommands = "No commands";
    public const string FiltersHeader = "Filters";
    public const string BrowseFiltered = "Browse results";

    /// <summary>How long typing must pause before TMDB is asked.</summary>
    public static readonly TimeSpan OnlineDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a closed palette keeps its search.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(5);

    private readonly ISearchService _search;
    private readonly ILibrary _library;
    private readonly PosterLoader _posters;
    private readonly PaletteActions _actions;
    private readonly ActivityHub _hub;
    private readonly TimeProvider _time;
    private readonly Action _close;
    private readonly bool _searchesServer;
    private MetadataProblem? _onlineProblem;
    private readonly BackgroundQuery _libraryQuery;
    private readonly IFacetSearch? _facets;
    private readonly RatingSwitches? _ratings;
    private IReadOnlyList<Facet> _facetHits = [];
    private IReadOnlyList<Facet> _onlineFacetHits = [];
    private IReadOnlyList<PersonCandidate> _peopleHits = [];
    private string _filterSearchText = "";

    private CancellationTokenSource? _onlineCancel;
    private IReadOnlyList<TitleCard> _libraryHits = [];
    private IReadOnlyList<OnlineResult> _onlineHits = [];
    private OnlineState? _onlineState; // null until TMDB answered for the current text
    private Task _libraryTask = Task.CompletedTask;
    private Task _onlineTask = Task.CompletedTask;
    private string? _lastFailure;
    private long _leftAt; // the time stamp of the last Leave
    private bool _libraryPending; // a viewer's library group hasn't answered for the current text
    private string _rowQuery = ""; // the text the rows being built answer for. Opening one of them remembers it
    private string? _chosenKey; // only arrow navigation and Show more pin a result across updates
    private PaletteSection? _scope; // a "Search people" command keeps the results to that section
    private readonly HashSet<PaletteSection> _expanded = []; // sections whose "Show more" was chosen for this text

    public SearchPaletteViewModel(
        ISearchService search,
        ILibrary library,
        PosterLoader posters,
        PaletteActions actions,
        ActivityHub hub,
        TimeProvider time,
        Action close,
        AppCapabilities? capabilities = null,
        IFacetSearch? facets = null,
        RatingSwitches? ratings = null,
        IOwnerLibrary? owner = null)
    {
        _owner = owner;
        _ratings = ratings;
        _facets = facets;
        _search = search;
        _library = library;
        _posters = posters;
        _actions = actions;
        _hub = hub;
        _time = time;
        _close = close;
        _searchesServer = capabilities?.Connection is not null;
        _libraryQuery = new BackgroundQuery(hub, "the search results", _searchesServer ? OnLibraryFailed : null, capabilities);
    }

    /// <summary>What the box holds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterHint), nameof(CanClear))]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilter), nameof(Placeholder), nameof(FilterEntryLabel), nameof(FilterEntryOpacity), nameof(FilterHint), nameof(CanClear))]
    public partial PaletteFilterKind? ActiveFilter { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilters), nameof(CanClear))]
    public partial IReadOnlyList<PaletteFilterChip> Filters { get; private set; } = [];

    public bool HasFilters => Filters.Count > 0;

    public bool HasActiveFilter => ActiveFilter is not null;

    public string FilterEntryLabel => ActiveFilter switch
    {
        PaletteFilterKind.Director => "Director",
        PaletteFilterKind.Year => "Year",
        PaletteFilterKind.Years => "Years",
        _ => "",
    };

    public double FilterEntryOpacity => HasActiveFilter ? 1 : 0;


    public string? FilterHint => ActiveFilter switch
    {
        PaletteFilterKind.Director => FilterValue(Query).Length == 0 ? "Type a director" : "Press Enter to add",
        PaletteFilterKind.Year => TryYear(FilterValue(Query), out _) ? "Press Enter to add" : "Enter a year (1870–2100)",
        PaletteFilterKind.Years => TryYears(FilterValue(Query), out _, out _) ? "Press Enter to add" : "Enter two years in order",
        _ => null,
    };

    /// <summary>The one section searched, beside the box ("People"). Null when every section is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScope), nameof(Placeholder), nameof(CanClear))]
    public partial string? ScopeText { get; private set; }

    public bool HasScope => ScopeText is not null;

    public string Placeholder => ActiveFilter is not null
        ? "Type to filter"
        : _scope is { } scope ? $"Search {HeaderOf(scope).ToLowerInvariant()}" : DefaultPlaceholder;

    /// <summary>Headers, notes and choices, in the order shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<PaletteRow> Rows { get; private set; } = [];

    /// <summary>Index into <see cref="Rows"/> of the row Enter opens; -1 when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected))]
    public partial int SelectedIndex { get; private set; } = -1;

    /// <summary>"No matches" once everything has answered and nothing was found. Otherwise null.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    public bool HasRows => Rows.Count > 0;

    public PaletteRow? Selected => SelectedIndex >= 0 && SelectedIndex < Rows.Count ? Rows[SelectedIndex] : null;

    /// <summary>Completes when the library part of the latest keystroke has been applied or dropped.</summary>
    public Task LibraryTask => _libraryTask;

    /// <summary>Completes when the latest keystroke has been answered in full (or dropped): library and online.</summary>
    public Task Settled => Task.WhenAll(_libraryTask, _onlineTask);

    /// <summary>Whether there is a search to clear: text, a filter or a section.</summary>
    public bool CanClear => Query.Length > 0 || HasActiveFilter || HasFilters || HasScope;

    /// <summary>The palette opened: the search left there a moment ago runs again, anything else starts empty.</summary>
    public void Open()
    {
        var searched = Query.Trim().Length > 0 || _filterSearchText.Length > 0 || HasFilters;
        var command = Query.TrimStart().StartsWith('>');
        if (searched && !command && _time.GetElapsedTime(_leftAt) < KeepFor) Update(Query);
        else Reset();
    }

    /// <summary>The palette closed: the search in flight stops.</summary>
    public void Leave()
    {
        _leftAt = _time.GetTimestamp();
        Cancel();
    }

    /// <summary>Empties the box and the results.</summary>
    [RelayCommand]
    public void Reset()
    {
        SetScope(null);
        ActiveFilter = null;
        Filters = [];
        _filterSearchText = "";
        Query = "";
        Update(""); // the text may already have been empty, which raises no change
    }

    private void Cancel()
    {
        _onlineCancel?.Cancel();
        _libraryQuery.Discard();
    }

    [RelayCommand]
    private void MoveDown() => Move(1);

    [RelayCommand]
    private void MoveUp() => Move(-1);

    [RelayCommand]
    private void OpenSelected() => Selected?.OpenCommand.Execute(null);

    [RelayCommand]
    private void Close() => _close();

    /// <summary>Escape peels one layer: the typed text first, then the section searched, then the palette.</summary>
    [RelayCommand]
    private void Escape()
    {
        if (Query.Length > 0) Query = "";
        else if (ActiveFilter is not null) CancelFilterEntry();
        else if (Filters.Count > 0) RemoveLastFilter();
        else if (_scope is not null) ClearScope();
        else _close();
    }

    [RelayCommand]
    private async Task CommitFilter()
    {
        if (ActiveFilter is not { } kind) return;
        var value = FilterValue(Query);
        if (kind == PaletteFilterKind.Director && value.Length == 0) return;
        if (kind == PaletteFilterKind.Year && !TryYear(value, out _)) return;
        if (kind == PaletteFilterKind.Years && !TryYears(value, out _, out _)) return;

        int? personId = null;
        var acting = false;
        var directing = false;
        if (kind == PaletteFilterKind.Director)
        {
            var typed = Query;
            await _onlineTask;
            if (ActiveFilter != kind || !string.Equals(Query, typed, StringComparison.Ordinal)) return;
            var normalized = TitleNormalizer.Normalize(value);
            var person = _peopleHits.FirstOrDefault(p => TitleNormalizer.Normalize(p.Name) == normalized);
            var directors = _peopleHits.Where(p => p.Department == "Directing").ToList();
            person ??= directors.Count == 1 ? directors[0] : null;
            if (person is not null)
            {
                value = person.Name;
                personId = person.Id;
            }
            else
            {
                var facet = _facetHits.FirstOrDefault(f => f.Kind == FacetKind.Director && f.PersonId > 0 &&
                    TitleNormalizer.Normalize(f.Value) == normalized);
                personId = facet?.PersonId;
            }
            acting = false;
            directing = true;
        }

        var chip = new PaletteFilterChip(kind, value, personId, acting, directing, () => RemoveFilter(kind));
        var replaceYears = kind is PaletteFilterKind.Year or PaletteFilterKind.Years;
        Filters = Filters.Where(existing => replaceYears
            ? existing.Kind is not (PaletteFilterKind.Year or PaletteFilterKind.Years)
            : existing.Kind != kind).Append(chip).ToList();
        var searchText = _filterSearchText;
        _filterSearchText = "";
        ActiveFilter = null;
        Query = searchText;
        Update(searchText);
    }

    /// <summary>Back to searching every section. Backspace in an empty box does it.</summary>
    [RelayCommand]
    private void ClearScope()
    {
        SetScope(null);
        Update(Query);
    }

    private void SetScope(PaletteSection? scope)
    {
        _scope = scope;
        ScopeText = scope is { } s ? HeaderOf(s) : null;
        OnPropertyChanged(nameof(Placeholder));
    }

    private bool TryEnterFilter(string value)
    {
        var text = value.TrimStart();
        var tokens = new (string Token, PaletteFilterKind Kind)[]
        {
            ("@years", PaletteFilterKind.Years),
            ("@year", PaletteFilterKind.Year),
            ("@director", PaletteFilterKind.Director),
        };

        foreach (var (token, kind) in tokens)
        {
            var index = text.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index < 0 || (index > 0 && !char.IsWhiteSpace(text[index - 1]))) continue;

            _filterSearchText = text[..index].TrimEnd();
            ActiveFilter = kind;
            Query = text[(index + token.Length)..].TrimStart(' ', '\t', '(');
            return true;
        }

        return false;
    }

    [RelayCommand]
    private void CancelFilterEntry()
    {
        var searchText = _filterSearchText;
        _filterSearchText = "";
        ActiveFilter = null;
        Query = searchText;
        Update(searchText);
    }

    [RelayCommand]
    private void RemoveLastFilter()
    {
        if (Filters.Count > 0) Filters = Filters.Take(Filters.Count - 1).ToList();
        Rebuild();
    }

    private void RemoveFilter(PaletteFilterKind kind)
    {
        Filters = Filters.Where(filter => filter.Kind != kind).ToList();
        Rebuild();
    }

    private static string FilterValue(string value) => value.Trim().Trim('(', ')').Trim();

    private static bool TryYear(string value, out int year) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out year) && year is >= 1870 and <= 2100;

    private static bool TryYears(string value, out int from, out int to)
    {
        var years = FilterValue(value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (years.Length == 2 && TryYear(years[0], out from) && TryYear(years[1], out to) && from <= to) return true;

        from = 0;
        to = 0;
        return false;
    }

    partial void OnQueryChanged(string value)
    {
        if (ActiveFilter is not null && _filterSearchText.Length > 0 &&
            value.StartsWith(_filterSearchText, StringComparison.Ordinal) && value.Length > _filterSearchText.Length &&
            char.IsWhiteSpace(value[_filterSearchText.Length]))
        {
            var remainder = value[_filterSearchText.Length..].TrimStart();
            if (remainder.StartsWith('@')) value = remainder;
        }
        if (ActiveFilter is not null && value.StartsWith('@'))
        {
            if (value.StartsWith("@years", StringComparison.OrdinalIgnoreCase))
            {
                ActiveFilter = PaletteFilterKind.Years;
                Query = value[6..].TrimStart(' ', '\t', '(');
                return;
            }

            var token = ActiveFilter == PaletteFilterKind.Year ? "@year" : ActiveFilter == PaletteFilterKind.Director ? "@director" : "@years";
            if (value.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            {
                Query = value[token.Length..].TrimStart(' ', '\t', '(');
                return;
            }
        }

        if (ActiveFilter == PaletteFilterKind.Year && value.StartsWith('s'))
        {
            ActiveFilter = PaletteFilterKind.Years;
            Query = value[1..];
            return;
        }

        if (ActiveFilter is null && TryEnterFilter(value)) return;
        Update(value);
    }

    private void Update(string text)
    {
        Cancel();
        _chosenKey = null;
        _expanded.Clear();
        _facetHits = [];
        _onlineHits = [];
        _onlineFacetHits = [];
        _peopleHits = [];
        _archivedOnline = NoneArchived;
        _onlineState = null;

        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed[0] == '>') // nothing typed, or commands: no search runs
        {
            _libraryHits = [];
            _archiveHits = [];
            _facetHits = [];
            _libraryPending = false;
            _libraryTask = Task.CompletedTask;
            _onlineTask = Task.CompletedTask;
            Rebuild();
        }
        else
        {
            var cancel = _onlineCancel = new CancellationTokenSource();
            if (_searchesServer)
            {
                // The last text's hits must go with it: Enter would open one of them.
                _libraryHits = [];
                _libraryPending = true;
                _libraryTask = Task.CompletedTask;
            }
            else
            {
                _libraryTask = SearchLibraryAsync(trimmed);
            }

            _onlineTask = RunOnlineAsync(trimmed, cancel.Token);
            Rebuild(); // the online group of the last keystroke goes at once
        }
    }

    private Task SearchLibraryAsync(string text) => _libraryQuery.RunAsync(
        () => (Titles: _library.SearchLocal(text, SearchService.MaxLibraryResults),
            Archive: _owner?.SearchArchive(text, SearchService.MaxLibraryResults) ?? [],
            Facets: _actions.Browse is null ? [] : _facets?.Find(text, MaxFacets) ?? Facets.Find(text, [], MaxFacets)),
        hits =>
        {
            _libraryHits = hits.Titles;
            _archiveHits = hits.Archive;
            _facetHits = hits.Facets;
            _libraryPending = false;
            Rebuild();
        });

    private void OnLibraryFailed()
    {
        _libraryPending = false;
        Rebuild();
    }

    // Waits out the pause, then asks the search service on the thread pool: its library part is synchronous work.
    private async Task RunOnlineAsync(string text, CancellationToken ct)
    {
        var library = Task.CompletedTask;
        try
        {
            await Task.Delay(OnlineDelay, _time, ct);
            if (_searchesServer) library = _libraryTask = SearchLibraryAsync(text);

            var (results, archived) = await Task.Run(async () =>
            {
                var found = await _search.SearchAsync(text, ct);
                return (found, ArchivedAmong(found.Online));
            }, ct);
            if (ct.IsCancellationRequested) return;

            _lastFailure = null;
            _archivedOnline = archived;
            _onlineHits = results.Online;
            _peopleHits = _actions.Browse is null ? [] : results.People ?? [];
            _onlineFacetHits = _actions.Browse is null ? [] : Facets.FindOnlineGenres(text, results.Genres ?? [], MaxFacets);
            _onlineState = results.State;
            _onlineProblem = results.Failure;
            Rebuild();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A newer keystroke, or the palette closed.
        }
        catch (OperationCanceledException)
        {
            // TMDB timed out without us cancelling: the same as being offline.
            ShowOffline();
        }
        catch (Exception e) when (_searchesServer && e is ServerUnreachableException or ApiException or IdentityChangedException)
        {
            // The status bar already says what's wrong with the connection.
            ShowOffline();
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) Report(e);
        }

        await library;
    }

    private void ShowOffline()
    {
        _onlineHits = [];
        _onlineFacetHits = [];
        _peopleHits = [];
        _onlineState = OnlineState.Offline;
        _onlineProblem = null;
        Rebuild();
    }

    private void Report(Exception e)
    {
        if (_searchesServer) ShowOffline(); // or "Searching" would stay
        if (e.Message == _lastFailure) return;

        _lastFailure = e.Message;
        _hub.Log(ActivityLevel.Error, $"Couldn't search online: {e.Message}");
    }

    private void Rebuild()
    {
        var rows = new List<PaletteRow>();
        var trimmed = Query.Trim();
        _rowQuery = trimmed;
        string? empty = null;

        if (trimmed.Length > 0 && trimmed[0] == '>')
        {
            var filter = trimmed[1..].Trim();
            var scopes = PaletteCommands.Filter(ScopeCommands, filter);
            var commands = _search.Commands(filter);
            if (commands.Count == 0 && scopes.Count == 0) empty = NoCommands;
            else
            {
                rows.Add(Header(CommandsHeader));
                rows.AddRange(scopes.Select(c => new PaletteRow(
                    $"command:{c.Id}", c.Label, null, PaletteRowKind.Item, () => ScopeTo(Enum.Parse<PaletteSection>(c.Id[6..])))));
                rows.AddRange(commands.Select(c => Item($"command:{c.Id}", c.Label, null, () => RunCommand(c.Id))));
            }
        }
        else if (trimmed.Length > 0)
        {
            if (Filters.Count > 0 && ActiveFilter is null) AddFilterBrowseRow(rows, trimmed);
            else
            {
                AddSections(rows, trimmed);
                AddArchive(rows);
                AddOnlineProblem(rows);
            }
            var waiting = _libraryPending || (_searchesServer && _onlineState is null);
            if (rows.Count == 0 && waiting) rows.Add(new PaletteRow("note:searching", SearchingNote, null, PaletteRowKind.Note, null));
            else if (rows.Count == 0 && _onlineState is not null) empty = NoMatches;
        }
        else if (_scope is null)
        {
            AddFilterBrowseRow(rows, trimmed);
            AddRecentGroup(rows);
        }

        // A title still listed keeps the poster found for it, so typing on doesn't flash placeholders.
        var found = Rows.Select(r => r.Poster).OfType<PosterCardViewModel>().DistinctBy(p => p.PosterPath).ToDictionary(p => p.PosterPath ?? "");
        foreach (var poster in rows.Select(r => r.Poster).OfType<PosterCardViewModel>())
        {
            if (found.TryGetValue(poster.PosterPath ?? "", out var before)) poster.Inherit(before);
        }

        Rows = rows;
        EmptyText = empty;
        var keptIndex = _chosenKey is null ? -1 : rows.FindIndex(r => r.IsSelectable && r.Key == _chosenKey);
        Select(keptIndex >= 0 ? keptIndex : rows.FindIndex(r => r.IsSelectable), chosen: keptIndex >= 0);
    }

    // With nothing typed: the searches the person opened a result of. Choosing one fills the box and searches again.
    private void AddRecentGroup(List<PaletteRow> rows)
    {
        var recent = _search.RecentSearches();
        if (recent.Count == 0) return;

        rows.Add(Header(RecentHeader));
        rows.AddRange(recent.Select(query => new PaletteRow($"recent:{query}", query, null, PaletteRowKind.Item, () => Query = query)));
    }

    // Opening a result is what makes a search worth remembering. Typing towards it, or looking one up again, is not.
    private Action Remembering(Action open)
    {
        var query = _rowQuery;
        return () =>
        {
            _search.RememberSearch(query);
            open();
        };
    }

    // ---- Sections ----

    private static readonly IReadOnlyList<PaletteCommand> ScopeCommands =
    [
        new("scope:Movies", "Search movies"),
        new("scope:Shows", "Search shows"),
        new("scope:People", "Search people"),
    ];

    private void ScopeTo(PaletteSection scope)
    {
        SetScope(scope);
        Query = "";
        Update("");
    }

    private void AddFilterBrowseRow(List<PaletteRow> rows, string text)
    {
        if (Filters.Count == 0 || _actions.Browse is not { } browse) return;

        var director = Filters.FirstOrDefault(f => f.Kind == PaletteFilterKind.Director);
        var year = Filters.FirstOrDefault(f => f.Kind == PaletteFilterKind.Year);
        var years = Filters.FirstOrDefault(f => f.Kind == PaletteFilterKind.Years);
        int? from = null;
        int? to = null;
        if (year is not null && int.TryParse(year.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var oneYear))
            from = to = oneYear;
        if (years is not null && TryYears(years.Value, out var first, out var last)) (from, to) = (first, last);

        var filter = new TitleFilter(Text: string.IsNullOrWhiteSpace(text) ? null : text,
            Director: director?.Value, YearFrom: from, YearTo: to);
        var name = string.Join(" · ", Filters.Select(f => f.Text));
        if (!string.IsNullOrWhiteSpace(text)) name = $"{name} · {text}";
        var target = BrowseTarget.Filtered(name, filter, director?.PersonId, director?.Acting == true, director?.Directing == true);
        rows.Add(Header(FiltersHeader));
        rows.Add(Item("filters:browse", BrowseFiltered, name, Remembering(() => browse(target))));
    }

    // A choice of a section, with how well its name answers the text and where it came from.
    private sealed record Entry(int Rank, bool Library, int Order, PaletteRow Row, double Interest = 0);

    private static List<Entry> OrderedEntries(PaletteSection section, List<Entry> entries)
    {
        // Reserve one exact match. Obscure namesakes then compete with the other phrase matches.
        var best = IsLibraryTitles(section) || IsOnlineTitles(section)
            ? entries.Where(e => e.Rank == SearchRank.Whole).MaxBy(e => e.Interest)
            : null;
        return entries.OrderBy(e => best is not null && e.Rank == SearchRank.Whole && e != best ? SearchRank.Start : e.Rank)
            .ThenByDescending(e => e.Library).ThenByDescending(e => e.Interest).ThenBy(e => e.Order).ToList();
    }

    // Movies, shows, people, genres, decades and tags, each under its heading. The library's movies and shows come first, so
    // what is found online never pushes them down. After them the section whose best choice answers the text best leads, so
    // "bob od" has Bob Odenkirk above the online films. Within a section the same rule orders the choices, then library
    // membership, title popularity and provider order.
    private void AddSections(List<PaletteRow> rows, string text)
    {
        var sections = new Dictionary<PaletteSection, List<Entry>>();
        void Add(PaletteSection section, Entry entry)
        {
            if (!InScope(section)) return;
            if (!sections.TryGetValue(section, out var list)) sections[section] = list = [];
            list.Add(entry);
        }

        AddTitles(text, Add);
        AddPeople(text, Add);
        AddOthers(text, Add);
        if (_actions.Browse is { } browse)
        {
            var order = 0;
            var local = _facetHits.Select(f => (f.Kind, TitleNormalizer.Normalize(f.Value))).ToHashSet();
            var facets = _facetHits.Concat(_onlineFacetHits)
                .Where(f => f.Kind is not (FacetKind.Actor or FacetKind.Director))
                .DistinctBy(f => (f.Kind, TitleNormalizer.Normalize(f.Value)));
            foreach (var facet in facets)
            {
                var section = SectionOf(facet.Kind);
                var isLocal = local.Contains((facet.Kind, TitleNormalizer.Normalize(facet.Value)));
                var titles = facet.Count == 0 ? "Online" : facet.Count == 1 ? "1 title" : string.Create(CultureInfo.InvariantCulture, $"{facet.Count} titles");
                Add(section, new Entry(SearchRank.Of(text, facet.Value), isLocal, order++, Item(
                    $"facet:{facet.Kind}:{facet.Value}", facet.Value, titles, Remembering(() => browse(BrowseTarget.Of(facet))))));
            }
        }

        var ordered = sections
            .Select(pair => (Section: pair.Key, Entries: OrderedEntries(pair.Key, pair.Value)))
            .OrderByDescending(group => IsLibraryTitles(group.Section))
            .ThenBy(group => group.Entries[0].Rank)
            .ThenBy(group => IsOnlineTitles(group.Section) ? PaletteSection.OnlineMovies : group.Section)
            .ThenByDescending(group => group.Entries[0].Interest)
            .ThenBy(group => group.Section);
        foreach (var (section, entries) in ordered)
        {
            rows.Add(Header(HeaderOf(section)));
            var whole = _scope is not null || _expanded.Contains(section) || entries.Count <= SectionSize + 1;
            rows.AddRange(entries.Take(whole ? entries.Count : SectionSize).Select(e => e.Row));
            if (!whole) rows.Add(MoreRow(section, entries.Count - SectionSize));
        }
    }

    // The library's hits open the local page. TMDB hits the library has (the local search missed them, for instance
    // because it matched the original title) open it too, and are listed once.
    private void AddTitles(string text, Action<PaletteSection, Entry> add)
    {
        var shown = new HashSet<int>();
        var order = 0;
        foreach (var card in _libraryHits)
        {
            if (!shown.Add(card.TitleId)) continue;
            add(SectionOf(card.Kind), new Entry(SearchRank.Title(text, card.Name), true, order++, LibraryItem(
                card.TitleId, card.Name, card.Year, card.PosterPath, RatingProjection.Of(card.Rating, card.RatingFrom, card.TmdbRating,
                    card.ImdbRating, card.TmdbVotes, card.ImdbVotes), card.Facts?.EpisodeCount), SearchRank.Interest(0, card.TmdbVotes)));
        }

        if (_onlineState != OnlineState.Ok) return;

        foreach (var hit in _onlineHits)
        {
            var c = hit.Candidate;
            if (_archivedOnline.ContainsKey((c.TmdbId, c.Kind))) continue; // in the Archive group

            var rank = SearchRank.Title(text, c);
            var ratings = RatingProjection.Of(c.Rating, c.RatingFrom, c.TmdbRating, c.ImdbRating, c.VoteCount, c.ImdbVotes);
            if (hit.LibraryTitleId is { } id)
            {
                if (shown.Add(id)) add(SectionOf(c.Kind), new Entry(rank, true, order++, LibraryItem(id, c.Name, c.Year, c.PosterPath, ratings, c.ShowEpisodes), SearchRank.Interest(c.Popularity, c.VoteCount)));
                continue;
            }

            var poster = PosterOf(c.Name, c.PosterPath);
            var row = Item($"online:{c.Kind}:{c.TmdbId}", c.Name, Describe(c.Year, ratings, false, c.ShowEpisodes),
                Remembering(() => _actions.OpenOnlineTitle(c.TmdbId, c.Kind)), poster);
            poster.LookupMissing(_search, c.TmdbId, c.Kind, c.ShowEpisodes, ratings, _ratings?.Current ?? RatingVisibility.All,
                (scores, count) => row.Detail = Describe(c.Year, scores.Concat(ratings).DistinctBy(r => r.Source).ToList(), false, count ?? c.ShowEpisodes));
            add(c.Kind == TitleKind.Movie ? PaletteSection.OnlineMovies : PaletteSection.OnlineShows, new Entry(rank, false, order++, row, SearchRank.Interest(c.Popularity, c.VoteCount)));
        }
    }

    // A person the library knows and the same person TMDB found are one choice: TMDB's, which lists all they did,
    // with how many library titles they are in.
    private void AddPeople(string text, Action<PaletteSection, Entry> add)
    {
        if (_actions.Browse is not { } browse) return;

        var known = _facetHits.Where(f => f.Kind is FacetKind.Actor or FacetKind.Director)
            .GroupBy(f => f.PersonId > 0 ? f.PersonId.ToString(CultureInfo.InvariantCulture) : NameKey(f.Value))
            .ToDictionary(g => g.Key, g => g.ToList());
        var order = 0;
        foreach (var person in _peopleHits)
        {
            var key = person.Id.ToString(CultureInfo.InvariantCulture);
            if (!known.Remove(key, out var facets) && known.Remove(NameKey(person.Name), out var named)) facets = named;

            var role = facets is { Count: > 0 } ? RoleOf(facets) : RoleOf(person.Department);
            add(PaletteSection.People, new Entry(SearchRank.Of(text, person.Name), facets is not null, order++, Item(
                $"person:{person.Id}", person.Name, PersonDetail(role, facets), Remembering(() => browse(BrowseTarget.Of(person))))));
        }

        foreach (var facets in known.Values)
        {
            var facet = facets[0];
            var key = facet.PersonId > 0 ? $"person:{facet.PersonId}" : NameKey(facet.Value);
            add(PaletteSection.People, new Entry(SearchRank.Of(text, facet.Value), true, order++, Item(
                key, facet.Value, PersonDetail(RoleOf(facets), facets),
                Remembering(() => browse(BrowseTarget.Of(facet))))));
        }
    }

    private void AddOthers(string text, Action<PaletteSection, Entry> add)
    {
        var order = 0;
        foreach (var hit in _actions.FindOthers?.Invoke(text) ?? [])
        {
            add(PaletteSection.OtherMedia, new Entry(SearchRank.Title(text, hit.Name), true, order++, Item(
                $"other:{hit.Key}", hit.Name, hit.Detail, Remembering(hit.Open))));
        }
    }

    private static string NameKey(string name) => "name:" + TitleNormalizer.Normalize(name);

    private static string? RoleOf(List<Facet> facets) =>
        facets.Any(f => f.Kind == FacetKind.Actor) ? "Actor" : facets.Any(f => f.Kind == FacetKind.Director) ? "Director" : null;

    // TMDB's department names what a person is known for.
    private static string? RoleOf(string? department) => department switch
    {
        null or "" => null,
        "Acting" => "Actor",
        "Directing" => "Director",
        "Writing" => "Writer",
        "Production" => "Producer",
        "Editing" => "Editor",
        _ => department,
    };

    // "Actor · 3 in library".
    private static string? PersonDetail(string? role, List<Facet>? facets)
    {
        var parts = new List<string>(2);
        if (role is not null) parts.Add(role);
        if (facets is { Count: > 0 })
        {
            var inLibrary = facets.Max(f => f.Count - f.WatchlistCount);
            if (inLibrary > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{inLibrary} in library"));
            else if (facets.Max(f => f.WatchlistCount) is > 0 and var saved)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{saved} saved"));
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    // Lists the rest of a section in place. The selection moves to the first choice it adds.
    private PaletteRow MoreRow(PaletteSection section, int hidden)
    {
        var key = $"more:{section}";
        return new PaletteRow(key, $"Show {hidden} more", null, PaletteRowKind.Item, () =>
        {
            var at = Rows.ToList().FindIndex(r => r.Key == key);
            _expanded.Add(section);
            Rebuild();
            if (at >= 0 && at < Rows.Count && Rows[at].IsSelectable) Select(at, chosen: true);
        });
    }

    private static PaletteSection SectionOf(TitleKind kind) => kind == TitleKind.Movie ? PaletteSection.Movies : PaletteSection.Shows;

    private static bool IsLibraryTitles(PaletteSection section) => section is PaletteSection.Movies or PaletteSection.Shows;

    private static bool IsOnlineTitles(PaletteSection section) => section is PaletteSection.OnlineMovies or PaletteSection.OnlineShows;

    // "Search movies" keeps the online ones too.
    private bool InScope(PaletteSection section) => _scope is not { } scope || scope == section || (scope, section) is
        (PaletteSection.Movies, PaletteSection.OnlineMovies) or (PaletteSection.Shows, PaletteSection.OnlineShows);

    private static PaletteSection SectionOf(FacetKind kind) => kind switch
    {
        FacetKind.Genre => PaletteSection.Genres,
        FacetKind.Decade => PaletteSection.Decades,
        FacetKind.Collection => PaletteSection.Collections,
        FacetKind.Studio => PaletteSection.Studios,
        FacetKind.Country => PaletteSection.Countries,
        FacetKind.Keyword => PaletteSection.Keywords,
        _ => PaletteSection.People,
    };

    private static string HeaderOf(PaletteSection section) => section switch
    {
        PaletteSection.Movies => MoviesHeader,
        PaletteSection.Shows => ShowsHeader,
        PaletteSection.OtherMedia => OtherMediaHeader,
        PaletteSection.OnlineMovies => OnlineMoviesHeader,
        PaletteSection.OnlineShows => OnlineShowsHeader,
        PaletteSection.People => PeopleHeader,
        PaletteSection.Genres => GenresHeader,
        PaletteSection.Decades => DecadesHeader,
        PaletteSection.Collections => FieldLabels.Of(TitleFields.Collection, TitleKind.Movie),
        PaletteSection.Studios => "Studios and networks",
        PaletteSection.Countries => FieldLabels.Of(TitleFields.Countries, TitleKind.Movie),
        PaletteSection.Keywords => FieldLabels.Of(TitleFields.Keywords, TitleKind.Movie),
        PaletteSection.Archive => ArchiveHeader,
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    // When TMDB could not answer, why, under its own heading after the sections.
    private void AddOnlineProblem(List<PaletteRow> rows)
    {
        switch (_onlineState)
        {
            case OnlineState.Offline:
                rows.Add(Header(OnlineHeader));
                rows.Add(new PaletteRow("note:offline", OfflineNote, null, PaletteRowKind.Note, null));
                break;
            case OnlineState.NoKey:
                rows.Add(Header(OnlineHeader));
                rows.Add(_searchesServer
                    ? new PaletteRow("note:no-key", ServerNoKeyNote, null, PaletteRowKind.Note, null)
                    : Item("key:missing", NoKeyChoice, null, _actions.OpenSettings));
                break;
            case OnlineState.KeyRejected:
                rows.Add(Header(OnlineHeader));
                rows.Add(new PaletteRow("note:rejected", ProblemNote(UnavailableReason.KeyRejected), null, PaletteRowKind.Note, null));
                break;
            case OnlineState.Limited:
                rows.Add(Header(OnlineHeader));
                rows.Add(new PaletteRow("note:limited", ProblemNote(UnavailableReason.RateLimited), null, PaletteRowKind.Note, null));
                break;
            case OnlineState.Failed:
                rows.Add(Header(OnlineHeader));
                rows.Add(new PaletteRow("note:failed", ProblemNote(UnavailableReason.ServerError), null, PaletteRowKind.Note, null));
                break;
        }
    }

    // Which service it is and when it ends, as the search said. The reason alone when it said no more. A viewer's
    // searches run on the owner's keys, so a key problem comes without advice there.
    private string ProblemNote(UnavailableReason reason) =>
        ProblemText.Line(_onlineProblem ?? new MetadataProblem(reason), _time, ownKeys: !_searchesServer);

    private PaletteRow LibraryItem(int titleId, string name, int? year, string? posterPath, IReadOnlyList<RatingPick> ratings, int? episodes) =>
        Item($"title:{titleId}", name, Describe(year, ratings, true, episodes), Remembering(() => _actions.OpenTitle(titleId)),
            PosterOf(name, posterPath));

    private PosterCardViewModel PosterOf(string name, string? posterPath) => PosterCardViewModel.Picture(posterPath, name, _posters);

    private static PaletteRow Header(string text) => new($"header:{text}", text, null, PaletteRowKind.Header, null);

    // Choosing closes the palette first, then does the thing.
    private PaletteRow Item(string key, string text, string? detail, Action action, PosterCardViewModel? poster = null) =>
        new(key, text, detail, PaletteRowKind.Item, () =>
        {
            _close();
            action();
        }) { Poster = poster };

    private void RunCommand(string id)
    {
        switch (id)
        {
            case "rescan":
                _ = _actions.Rescan();
                break;
            case "settings":
                _actions.OpenSettings();
                break;
            case "hidden":
                _actions.ShowHidden();
                break;
        }
    }

    /// <summary>
    /// "Library · 1999 · ★ 8.2 IMDb". The section says whether it is a movie or a show. A missing year or rating is left
    /// out, and so is an unknown source.
    /// </summary>
    private string? Describe(int? year, IReadOnlyList<RatingPick> ratings, bool library, int? episodes)
    {
        var parts = new List<string>(3);
        if (library) parts.Add(LibraryTag);
        if (year is { } y) parts.Add(y.ToString(CultureInfo.InvariantCulture));
        if (episodes is > 0) parts.Add(Plural.Of(episodes.Value, "episode"));
        var visible = _ratings?.Current ?? RatingVisibility.All;
        var shown = visible.Shown(ratings);
        if (shown.Count > 0)
        {
            var first = shown[0];
            parts.Add("★ " + first.Value.ToString("0.0", CultureInfo.InvariantCulture)
                + (first.Icon is { } source ? " " + SourcePill.Name(source) : "")
                + (first.Votes > 0 ? " " + RatingLabel.FormatVotes(first.Votes) : ""));
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    // The selection wraps round, and headers and notes are skipped.
    private void Move(int step)
    {
        var choices = new List<int>();
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].IsSelectable) choices.Add(i);
        }

        if (choices.Count == 0) return;

        var at = choices.IndexOf(SelectedIndex);
        var next = at < 0 ? (step > 0 ? 0 : choices.Count - 1) : (at + step + choices.Count) % choices.Count;
        Select(choices[next], chosen: true);
    }

    private void Select(int index, bool chosen)
    {
        _chosenKey = chosen ? Rows[index].Key : null;
        foreach (var row in Rows) row.IsSelected = false;
        SelectedIndex = index;
        OnPropertyChanged(nameof(Selected)); // the rows may be new while the index is not
        if (Selected is { } selected) selected.IsSelected = true;
    }
}
