using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The full lists the Home rows open.</summary>
public enum ListKind { ContinueWatching, RecentlyAdded }

/// <summary>
/// The list behind a Home row's arrow: every in-progress item, or the whole library newest first. Rows are virtualized,
/// so a library of thousands costs one screenful of controls.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "Closed disposes the feed.")]
public sealed partial class ListViewModel : PageViewModel, IServerPage, ICardPage, ISelectionPage
{
    private readonly ListKind _kind;
    private readonly ILibrary _library;
    private readonly PosterLoader _posters;
    private readonly PageActions _actions;
    private readonly BackgroundQuery _query;
    private readonly ActivityHub _hub;
    private readonly CardMenu? _menu;
    private readonly RatingSwitches? _ratings;
    private readonly ListLooks _looks;
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private StatusFeed? _feed;

    public ListViewModel(
        ListKind kind, ILibrary library, ActivityHub hub, PosterLoader posters, PageActions actions,
        AppCapabilities? capabilities = null, CardMenu? menu = null, RatingSwitches? ratings = null, ListLooks? looks = null)
        : base(kind == ListKind.ContinueWatching ? "Continue watching" : "Recently added")
    {
        _kind = kind;
        _library = library;
        _posters = posters;
        _actions = actions;
        _hub = hub;
        _menu = menu;
        _ratings = ratings;
        _looks = looks ?? new ListLooks();
        Look = _looks.For(kind);
        _query = new BackgroundQuery(hub, Title, NoteLoadFailed, capabilities);
        Selection = new CardSelection<PosterCardViewModel>(
            () => Items, (capabilities ?? AppCapabilities.Local).CanEditLibrary, cards => _menu?.ForSelection(cards, this) ?? []);
    }

    public ListKind Kind => _kind;

    /// <summary>Poster tiles or rows. The choice is kept for this list's next visit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTiles), nameof(ShowRows))]
    public partial ListLook Look { get; set; }

    public bool ShowTiles => Look == ListLook.Tiles;

    public bool ShowRows => Look == ListLook.List;

    [RelayCommand]
    private void ShowAsTiles() => Look = ListLook.Tiles;

    [RelayCommand]
    private void ShowAsList() => Look = ListLook.List;

    partial void OnLookChanged(ListLook value) => _looks.Save(_kind, value);

    public CardSelection<PosterCardViewModel> Selection { get; }

    CardSelection ISelectionPage.Selection => Selection;

    public event Action<string?, int>? FocusRequested;

    public string EmptyText => _kind == ListKind.ContinueWatching ? "Nothing in progress" : BusyTitle ?? "Nothing added yet";

    /// <summary>"Titles appear as they're found." under <see cref="EmptyText"/> while the library is filling. Empty otherwise.</summary>
    public string EmptyHint => BusyTitle is null ? "" : LibraryBusy.Line;

    public bool HasEmptyHint => EmptyHint.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(EmptyHint), nameof(HasEmptyHint))]
    private partial string? BusyTitle { get; set; }

    /// <summary>The rows. A refresh that adds or removes a few changes the list row by row, so the focused row stays.</summary>
    public BulkObservableCollection<PosterCardViewModel> Items { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoaded { get; private set; }

    public bool ShowEmpty => IsLoaded && Items.Count == 0;

    // The shell opens a list (and brings one back from the back stack) through RefreshAsync.
    public override Task RefreshAsync()
    {
        FollowScans();
        var known = _known;
        return _query.RunAsync(() => Load(known), cards =>
        {
            if (!PosterCards.SameCards(Items, cards))
            {
                CollectionUpdate.Apply(Items, cards);
                Selection.Sync();
                OnPropertyChanged(nameof(ShowEmpty));
            }

            _known = PosterCards.Index(cards);
            IsLoaded = true;
        });
    }

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is PosterCardViewModel card ? Items.IndexOf(card) : 0;
        Selection.Clear();
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, place);
    }

    // A new list is made for each visit, and the hub lives as long as the app: leaving lets go of it.
    public override void Closed()
    {
        Selection.Clear();
        _feed?.Dispose();
        _feed = null;
    }

    // A scan only ever adds to the newest-first list. Nothing it finds is in progress yet.
    private void FollowScans()
    {
        if (_kind != ListKind.RecentlyAdded || _feed is not null) return;
        BusyTitle = LibraryBusy.Title(_hub.Current);
        _feed = new StatusFeed(_hub, status => BusyTitle = LibraryBusy.Title(status));
    }

    // Thread pool. int.MaxValue asks for everything.
    private IReadOnlyList<PosterCardViewModel> Load(IReadOnlyDictionary<string, PosterCardViewModel> known)
    {

        return _kind == ListKind.ContinueWatching
            ? PosterCards.Build(_library.ContinueWatching(int.MaxValue), known,
                item => WithMenu(PosterCardViewModel.For(item, _posters, card => _actions.PlayFile(card.FileId!.Value),
                        card => _actions.OpenTitle(card.TitleId))
                    .Limit(_ratings, RatingPlace.ContinueWatching)))
            : PosterCards.Build(_library.RecentlyAdded(int.MaxValue), known,
                card => WithMenu(PosterCardViewModel.Recent(card, _posters, _actions, c => PosterCards.Dismiss(_library, _hub, c.TitleId),
                        withDate: true, waiting: _hub.Current.IdentificationPause)
                    .Limit(_ratings, RatingPlace.RecentlyAdded)));
    }

    // Inside a selection of several, the menu acts on all of them.
    private PosterCardViewModel WithMenu(PosterCardViewModel card)
    {
        if (_menu is { } menu)
        {
            card.Menu = () => Selection.Count > 1 && Selection.Contains(card)
                ? menu.ForSelection(Selection.Selected(), this)
                : menu.ForCard(card, this);
        }

        return card;
    }
}

/// <summary>
/// Where dragged cards can be dropped: a collection, or a new one when <paramref name="Id"/> is null. With
/// <paramref name="Removes"/>, the drop takes them out of collection <paramref name="Id"/>. <paramref name="Holds"/>
/// marks a collection that holds every dragged title already, which the drop takes them out of too.
/// </summary>
public sealed record DropTarget(int? Id, string Name, bool Removes = false, bool Holds = false)
{
    /// <summary>The collections as places for dragged cards, each marked when it holds them all.</summary>
    public static IEnumerable<DropTarget> For(IEnumerable<CollectionName> collections, IReadOnlyList<PosterItemViewModel> carried)
    {
        var cards = carried.OfType<PosterCardViewModel>().ToList();
        return collections.Select(c => new DropTarget(c.Id, c.Name, Holds: cards.Count > 0 && cards.All(c.Holds)));
    }

    /// <summary>Whether a drop here puts the cards into the collection.</summary>
    public bool Adds => !Removes && !Holds;
}

/// <summary>A sort the grid offers.</summary>
public sealed record SortOption(TitleSort Sort, string Label)
{
    /// <summary>The ratings given on this PC, highest first. Titles without one follow, and equal ones go by <see cref="Sort"/>.</summary>
    public static SortOption MyRating { get; } = new(TitleSort.Name, "My rating") { ByMyRating = true };

    public bool ByMyRating { get; private init; }
}

/// <summary>
/// The Movies or Shows page: a poster grid of every title of its kind, with a sort, a text filter and the Filters panel,
/// whose "Show hidden" box makes the page load hidden titles too. The library sorts and hides. The text filter runs in
/// memory on the loaded titles, so typing never queries the database. In the custom sort, dragging a title moves it,
/// and the library stores the order.
/// </summary>
public sealed partial class TitleGridViewModel : PageViewModel, IServerPage, ICardPage, ISelectionPage
{
    private static readonly SortOption[] Sorts =
    [
        new SortOption(TitleSort.Name, "Name"),
        new SortOption(TitleSort.Year, "Year"),
        new SortOption(TitleSort.DateAdded, "Date added"),
    ];

    // A viewer can't store an order.
    private static readonly SortOption[] OwnerSorts = [.. Sorts, new SortOption(TitleSort.Custom, "Custom")];

    private readonly TitleKind _kind;
    private readonly ILibrary _library;
    private readonly IOwnerLibrary? _owner;
    private readonly ActivityHub _hub;
    private readonly PosterLoader _posters;
    private readonly PageActions _actions;
    private readonly BackgroundQuery _query;
    private readonly AppCapabilities _capabilities;
    private readonly CardMenu? _menu;
    private readonly RatingSwitches? _ratings;
    private IReadOnlyList<PosterCardViewModel> _all = [];
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();

    public TitleGridViewModel(
        TitleKind kind, ILibrary library, ActivityHub hub, PosterLoader posters, PageActions actions,
        AppCapabilities? capabilities = null, CardMenu? menu = null, RatingSwitches? ratings = null, IOwnerLibrary? owner = null)
        : base(kind == TitleKind.Movie ? "Movies" : "Shows")
    {
        _kind = kind;
        _library = library;
        _owner = owner;
        _hub = hub;
        _posters = posters;
        _actions = actions;
        _capabilities = capabilities ?? AppCapabilities.Local;
        _menu = menu;
        _ratings = ratings;
        SortOptions = Offered();
        Filter = new FilterBarViewModel(showSeen: true, showHiddenSwitch: CanShowHidden, minimumVotes: null)
        {
            FindOnline = actions.Browse is { } browse
                ? () => browse(BrowseTarget.Online(kind), Filter!.Picks with { DownloadedOnly = false, Seen = null })
                : null,
            SaveAsCollection = menu is { CanCollect: true } ? () => _ = SaveFilterAsync(menu) : null,
        };
        Filter.Changed += ApplyFilter;
        Filter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FilterBarViewModel.ShowHidden)) return;

            OnPropertyChanged(nameof(ShowHidden));
            _ = RefreshAsync();
        };
        Selection = new CardSelection<PosterCardViewModel>(
            () => Items.OfType<PosterCardViewModel>(), _capabilities.CanEditLibrary, cards => _menu?.ForSelection(cards, this) ?? []);
        _query = new BackgroundQuery(hub, Title, NoteLoadFailed, _capabilities);
        BusyTitle = LibraryBusy.Title(hub.Current);
        _ = new StatusFeed(hub, status => BusyTitle = LibraryBusy.Title(status));
    }

    /// <summary>"My rating" is among them while titles can be rated.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SortOption> SortOptions { get; private set; }

    /// <summary>Dragging a title moves it: in the custom sort of this PC's own library, once the titles are loaded.</summary>
    public bool CanReorder => IsLoaded && _owner is not null && SelectedSort.Sort == TitleSort.Custom;

    /// <summary>
    /// What a drag that starts on this card carries to a collection or to another place: the card, or every selected
    /// card when it is one of several. Nothing where the library can't be edited.
    /// </summary>
    public IReadOnlyList<PosterItemViewModel> Carried(PosterItemViewModel item)
    {
        if ((_menu is null && !CanReorder) || !_capabilities.CanEditLibrary || item is not PosterCardViewModel card) return [];

        // In the order of the page, whatever order they were selected in.
        return Selection.Count > 1 && Selection.Contains(card) ? Items.Where(i => i is PosterCardViewModel c && Selection.Contains(c)).ToList() : [card];
    }

    /// <summary>
    /// Moves the cards, in the order they have, to before the card now at <paramref name="index"/> of the page. The
    /// page's count is its end. A filter hides some titles: the cards land right before that card among all of them,
    /// or right after the last one shown. The page shows the new order at once and the library stores it.
    /// </summary>
    public void Move(IReadOnlyList<PosterItemViewModel> carried, int index)
    {
        if (carried.Count == 0 || !CanReorder || _owner is not { } owner) return;

        var moving = carried.OfType<PosterCardViewModel>().ToHashSet();
        var shown = Items.OfType<PosterCardViewModel>().ToList();
        var rest = _all.Where(c => !moving.Contains(c)).ToList();
        var before = shown.Skip(Math.Clamp(index, 0, shown.Count)).FirstOrDefault(c => !moving.Contains(c));
        var lastShown = shown.LastOrDefault(c => !moving.Contains(c));
        var at = before is not null ? rest.IndexOf(before) : lastShown is not null ? rest.IndexOf(lastShown) + 1 : rest.Count;
        rest.InsertRange(at, _all.Where(moving.Contains));
        if (rest.SequenceEqual(_all)) return;

        _all = rest;
        ApplyFilter();
        var titleIds = rest.Select(c => c.TitleId).ToList();
        _ = BackgroundWrite.RunAsync(_hub, "store the new order", () => owner.ReorderTitles(titleIds));
    }

    /// <summary>Over the cards while one is dragged in a sort that can't be rearranged. Null in the custom sort.</summary>
    public string? SortHint =>
        CanReorder || !SortOptions.Any(o => o.Sort == TitleSort.Custom) ? null : "Choose Custom sorting to rearrange titles";

    /// <summary>What dragged cards can be dropped on: a new collection, then every collection by name.</summary>
    public IReadOnlyList<DropTarget> DropTargets(IReadOnlyList<PosterItemViewModel> carried) =>
        [new DropTarget(null, "New collection"), .. DropTarget.For(_menu?.Collections ?? [], carried)];

    /// <summary>
    /// Adds the dropped cards' titles to the collection, or takes them out of one that holds them all. A new one asks
    /// for its name first.
    /// </summary>
    public Task DropOnAsync(DropTarget target, IReadOnlyList<PosterItemViewModel> items)
    {
        var cards = items.OfType<PosterCardViewModel>().ToList();
        if (_menu is null || cards.Count == 0) return Task.CompletedTask;

        return target.Id is { } id ? _menu.SetMembershipAsync(id, cards, target.Adds, this) : _menu.NewCollectionAsync(cards, this);
    }

    /// <summary>Hidden titles never leave the owner's PC, so a viewer has nothing to switch on.</summary>
    public bool CanShowHidden => _capabilities.CanEditLibrary;

    public CardSelection<PosterCardViewModel> Selection { get; }

    CardSelection ISelectionPage.Selection => Selection;

    public SortOption SelectedSort
    {
        get;
        set
        {
            if (value is null || value == field) return; // the box reports null while its list is replaced

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanReorder));
            _ = RefreshAsync();
        }
    } = Sorts[0];

    private SortOption[] Offered()
    {
        var sorts = _capabilities.CanEditLibrary ? OwnerSorts : Sorts;
        return _ratings?.Mine is null ? sorts : [.. Sorts, SortOption.MyRating, .. sorts.Skip(Sorts.Length)];
    }

    // The sort and the filter come and go with the addon that keeps the ratings.
    private void OfferMyRating()
    {
        Filter.OfferMyRating(_ratings?.Mine is not null);
        var sorts = Offered();
        if (sorts.SequenceEqual(SortOptions)) return;

        SortOptions = sorts;
        if (sorts.Contains(SelectedSort)) OnPropertyChanged(nameof(SelectedSort)); // the box lost it with its list
        else SelectedSort = Sorts[0];
    }

    /// <summary>The filter box and the Filters panel.</summary>
    public FilterBarViewModel Filter { get; }

    /// <summary>What the filter box holds.</summary>
    public string FilterText
    {
        get => Filter.Text ?? "";
        set => Filter.Text = value;
    }

    /// <summary>Also list the titles the user hid. They are drawn faded. The Filters panel holds the switch.</summary>
    public bool ShowHidden
    {
        get => Filter.ShowHidden;
        set => Filter.ShowHidden = value;
    }

    /// <summary>
    /// The title cards that match the filter. A refresh that adds or removes a few changes the list item by item, so
    /// the focused one stays. Another sort or a typed filter replaces it in one change.
    /// </summary>
    public BulkObservableCollection<PosterItemViewModel> Items { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(EmptyTitle), nameof(EmptyHint), nameof(HasEmptyHint), nameof(CanReorder))]
    public partial bool IsLoaded { get; private set; }

    public bool ShowEmpty => IsLoaded && Items.Count == 0;

    // Something is there, so an empty grid means the filter matched none of it.
    private bool HasContent => _all.Count > 0;

    // The page is empty while files that look like what it lists wait for a match.
    private bool _isReviewNeeded;

    public string EmptyTitle => HasContent ? "Nothing matches"
        : BusyTitle ?? (_kind == TitleKind.Movie ? "No movies yet" : "No shows yet");

    public string EmptyHint => HasContent ? ""
        : BusyTitle is not null ? LibraryBusy.Line
        : !_capabilities.ManagesFolders ? ""
        : _isReviewNeeded ? "Choose a match in Needs review."
        : _kind == TitleKind.Movie ? "Add a folder that has movies." : "Add a folder that has shows.";

    public bool HasEmptyHint => EmptyHint.Length > 0;

    /// <summary>"Scanning folders…" or "Identifying 3 files…" while the library is filling. Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyTitle), nameof(EmptyHint), nameof(HasEmptyHint))]
    private partial string? BusyTitle { get; set; }

    public override bool RefreshesWhileHidden => false;

    public event Action<string?, int>? FocusRequested;

    public override void Opened() => ArriveAfter(IsLoaded, RefreshAsync());

    protected override Task LoadFirstAsync() => IsLoaded ? Task.CompletedTask : RefreshAsync();

    public override void Closed() => Selection.Clear();

    public override Task RefreshAsync()
    {
        OfferMyRating();
        var sort = SelectedSort;
        var includeHidden = ShowHidden;
        var known = _known;
        return _query.RunAsync(() => Load(sort, includeHidden, known), loaded =>
        {
            (var titles, _isReviewNeeded) = loaded;
            _known = PosterCards.Index(titles);
            Filter.Offer(FilterOptions.From(titles.Select(c => c.Subject!)));
            OfferVotes(titles);
            if (!IsLoaded || !PosterCards.SameCards(_all, titles))
            {
                _all = titles;
                ApplyFilter();
            }

            IsLoaded = true;
        });
    }

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is null ? 0 : Items.IndexOf(from);
        Selection.Clear();
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, place);
    }

    // Thread pool.
    private (List<PosterCardViewModel> Cards, bool IsReviewNeeded) Load(
        SortOption sort, bool includeHidden, IReadOnlyDictionary<string, PosterCardViewModel> known)
    {
        var cards = PosterCards.Build(_library.Titles(_kind, sort.Sort, includeHidden), known, Card);
        if (cards.Count == 0) return (cards, _library.NeedsReview().Any(r => r.Kind == MediaKind.Episode == (_kind == TitleKind.Show)));

        return (sort.ByMyRating ? cards.OrderByDescending(c => c.MyRating ?? 0).ToList() : cards, false);
    }

    private PosterCardViewModel Card(TitleCard title)
    {
        var card = PosterCardViewModel.For(title, _posters, c => _actions.OpenTitle(c.TitleId), waiting: _hub.Current.IdentificationPause)
            .Limit(_ratings, _kind == TitleKind.Movie ? RatingPlace.Movies : RatingPlace.Shows);
        if (_menu is { } menu)
        {
            // Inside a selection of several, the menu acts on all of them.
            card.Menu = () => Selection.Count > 1 && Selection.Contains(card)
                ? menu.ForSelection(Selection.Selected(), this)
                : menu.ForCard(card, this);
        }

        return card;
    }

    // The vote range is offered for each source whose ratings show on these cards and that some title has a count from.
    private void OfferVotes(IReadOnlyList<PosterCardViewModel> titles)
    {
        var visible = _ratings?.Current ?? RatingVisibility.All;
        var place = _kind == TitleKind.Movie ? RatingPlace.Movies : RatingPlace.Shows;
        var hasImdb = visible.Allows(RatingSource.Imdb, place) && titles.Any(c => c.Source is TitleCard { ImdbVotes: > 0 });
        var hasTmdb = visible.Allows(RatingSource.Tmdb, place) && titles.Any(c => c.Source is TitleCard { TmdbVotes: > 0 });
        Filter.OfferCredits(parts: false, hasImdb, hasTmdb, _ratings?.Lead ?? RatingSource.Tmdb);
    }

    // Hidden titles are not in a collection's count either.
    private Task SaveFilterAsync(CardMenu menu) =>
        menu.NewAutoCollectionAsync(Filter.Full with { Kind = _kind }, Items.Count(i => i is not PosterCardViewModel { Source: TitleCard { Hidden: true } }));

    private void ApplyFilter()
    {
        var filter = Filter.Full;
        var items = _all.Where(c => filter.Matches(c.Subject!) && Filter.MineMatches(c)).ToList();
        if (!PosterCards.SameCards(Items, items))
        {
            CollectionUpdate.Apply(Items, items);
            Selection.Sync();
        }

        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyTitle)); // the titles may have changed without Items changing
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(HasEmptyHint));
    }
}
