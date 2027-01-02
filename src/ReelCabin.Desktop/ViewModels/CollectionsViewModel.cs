using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>How the Collections page lists its tiles and the titles of a collection.</summary>
public enum CollectionSort
{
    /// <summary>The order made by dragging. Titles that were never moved go newest first, and what is added goes last.</summary>
    Custom,
    Name,
}

public sealed record CollectionSortOption(CollectionSort Sort, string Label);

/// <summary>
/// The Collections page. It lists the collections as folder tiles. Opening one shows its titles in two groups: the
/// ones in the library, then the ones that are only on the watchlist. "Add titles" turns the open collection into a
/// picker: every library and watchlist title, narrowed by what is typed, where a click puts a title in or takes it out.
/// The tiles and the titles of a collection are in a custom order that dragging changes. Sorting by name leaves it stored.
/// </summary>
public sealed partial class CollectionsViewModel : PageViewModel, ICardPage, ISelectionPage
{
    public const string RemoveEntry = "Remove from collection";

    private static readonly CollectionSortOption[] Sorts =
    [
        new CollectionSortOption(CollectionSort.Custom, "Custom"),
        new CollectionSortOption(CollectionSort.Name, "Name"),
    ];

    private readonly ICollectionLibrary _library;
    private readonly IWatchlist? _watchlist;
    private readonly ActivityHub _hub;
    private readonly PosterLoader _posters;
    private readonly Action<int> _openTitle;
    private readonly Action<int, TitleKind> _openOnline;
    private readonly CardMenu _menu;
    private readonly RatingSwitches? _ratings;
    private readonly CollectionLooks _looks;
    private readonly BackgroundQuery _query;
    private IReadOnlyList<Loaded> _collections = [];
    private IReadOnlyList<PosterCardViewModel> _titles = [];
    private IReadOnlyList<PosterCardViewModel> _wanted = [];
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private IReadOnlyDictionary<int, CollectionTileViewModel> _tiles = new Dictionary<int, CollectionTileViewModel>();
    private int? _openId;
    private double _scrollOutside; // where the tiles were when a collection was opened, put back on leaving it

    public CollectionsViewModel(
        ICollectionLibrary library, IWatchlist? watchlist, ActivityHub hub, PosterLoader posters, Action<int> openTitle,
        Action<int, TitleKind> openOnline, CardMenu menu, RatingSwitches? ratings = null,
        CollectionLooks? looks = null, AppCapabilities? capabilities = null)
        : base("Collections")
    {
        _library = library;
        _watchlist = watchlist;
        _hub = hub;
        _posters = posters;
        _openTitle = openTitle;
        _openOnline = openOnline;
        _menu = menu;
        _ratings = ratings;
        _looks = looks ?? new CollectionLooks();
        _looks.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            foreach (var collection in _collections) collection.Tile.Wear(collection.Tile.Look, _looks.App);
        });
        _query = new BackgroundQuery(hub, "the collections", NoteLoadFailed, capabilities);
        Selection = new CardSelection<PosterCardViewModel>(
            () => Items.Concat(Saved).OfType<PosterCardViewModel>(), enabled: true, SelectionEntries);
        AutoAdd.Changed += StorePick;
        Selection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CardSelection.IsActive)) OnPropertyChanged(nameof(ShowsMarks));
        };
    }

    /// <summary>The collection tiles. Inside a collection its library titles. While adding, the library titles to pick from.</summary>
    public BulkObservableCollection<PosterItemViewModel> Items { get; } = new();

    /// <summary>Inside a collection, its watchlist titles. While adding, the watchlist titles to pick from.</summary>
    public BulkObservableCollection<PosterItemViewModel> Saved { get; } = new();

    public CardSelection<PosterCardViewModel> Selection { get; }

    CardSelection ISelectionPage.Selection => Selection;

    /// <summary>The name of the open collection. Null on the list of collections.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(Heading), nameof(CanStartAdding), nameof(ShowCollectionActions), nameof(ShowAutoAddLine))]
    public partial string? CollectionName { get; private set; }

    public bool IsOpen => CollectionName is not null;

    public string Heading => CollectionName ?? Title;

    /// <summary>The open collection shows what can be added: a click on a card puts it in or takes it out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartAdding), nameof(ShowCollectionActions), nameof(ShowAutoAddLine), nameof(ShowsMarks), nameof(ShowSort))]
    public partial bool IsAdding { get; private set; }

    public IReadOnlyList<CollectionSortOption> SortOptions => Sorts;

    /// <summary>The order of the tiles and of the titles in a collection. The titles to add are always by name.</summary>
    [ObservableProperty]
    public partial CollectionSortOption SelectedSort { get; set; } = Sorts[0];

    public bool ShowSort => !IsAdding;

    /// <summary>Dragging changes the order: in the custom order, and not among the titles to add.</summary>
    public bool CanReorder => IsLoaded && !IsAdding && SelectedSort.Sort == CollectionSort.Custom;

    public bool CanStartAdding => IsOpen && !IsAdding;

    public bool ShowCollectionActions => IsOpen && !IsAdding;

    /// <summary>What is typed to find a title to add.</summary>
    [ObservableProperty]
    public partial string AddText { get; set; } = "";

    /// <summary>Every card shows its round mark: while adding, and while cards are selected.</summary>
    public bool ShowsMarks => IsAdding || Selection.IsActive;

    public bool HasSaved => Saved.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(CanReorder))]
    public partial bool IsLoaded { get; private set; }

    public bool ShowEmpty => IsLoaded && Items.Count == 0 && Saved.Count == 0;

    public string EmptyTitle => IsAdding || AutoAddLine is not null ? "Nothing matches" : IsOpen ? "Nothing here yet" : "No collections yet";

    public string EmptyHint => IsAdding || AutoAddLine is not null ? "" : IsOpen ? "Choose Add titles or Auto-add." : "Choose New collection.";

    public bool HasEmptyHint => EmptyHint.Length > 0;

    public override bool RefreshesWhileHidden => false;

    public event Action<string?, int>? FocusRequested;

    /// <summary>Raised to scroll the page: to the top on opening a collection, back to where it was on leaving.</summary>
    public event Action<double>? ScrollRequested;

    /// <summary>Raised when "Add titles" starts, so the view puts the caret in the box.</summary>
    public event Action? AddingStarted;

    public override void Opened() => ArriveAfter(IsLoaded, RefreshAsync());

    protected override Task LoadFirstAsync() => IsLoaded ? Task.CompletedTask : RefreshAsync();

    public override void Closed() => Selection.Clear();

    public override Task RefreshAsync()
    {
        var known = _known;
        var tiles = _tiles;
        return _query.RunAsync(() => Load(known, tiles), data =>
        {
            _known = PosterCards.Index(data.Titles.Concat(data.Wanted).Concat(data.Kept));
            _tiles = data.Collections.ToDictionary(c => c.Tile.Id, c => c.Tile);
            _collections = data.Collections;
            foreach (var collection in data.Collections) collection.Tile.Wear(collection.Look, _looks.App);
            _titles = data.Titles;
            _wanted = data.Wanted;
            OfferFilters(data.Options, data.Titles);
            FollowOpenCollection();
            FollowFilter();
            Show();
            IsLoaded = true;
        });
    }

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is null ? 0 : Math.Max(Items.IndexOf(from), Saved.IndexOf(from));
        Selection.Clear();
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, Math.Max(place, 0));
    }

    /// <summary>Shows the titles of a collection in place of the tiles.</summary>
    public void OpenCollection(int id)
    {
        if (_collections.FirstOrDefault(c => c.Tile.Id == id) is not { } collection) return;

        if (_openId is null) _scrollOutside = ScrollOffset;
        _openId = id;
        CollectionName = collection.Tile.Name;
        FollowFilter(opening: true);
        Show();
        Scroll(0);
        FocusRequested?.Invoke(null, 0);
    }

    /// <summary>Back from a collection to the tiles, as they were left.</summary>
    [RelayCommand]
    public void CloseCollection()
    {
        if (_openId is not { } id) return;

        StopAdding();
        Selection.Clear();
        _openId = null;
        CollectionName = null;
        FollowFilter();
        Show();
        Scroll(_scrollOutside);
        FocusRequested?.Invoke($"c{id}", 0);
    }

    // Adding ends first, then the collection closes.
    public override bool GoBack()
    {
        if (IsAdding) StopAdding();
        else if (IsOpen) CloseCollection();
        else return false;
        return true;
    }

    [RelayCommand]
    private Task NewCollectionAsync() => _menu.NewCollectionAsync([], this);

    [RelayCommand]
    private Task RenameCollectionAsync() => _openId is { } id
        ? _menu.RenameCollectionAsync(id, CollectionName!, [], this)
        : Task.CompletedTask;

    [RelayCommand]
    private Task DeleteCollectionAsync() => _openId is { } id
        ? _menu.DeleteCollectionAsync(id, CollectionName!, [], this)
        : Task.CompletedTask;

    [RelayCommand]
    public void StartAdding()
    {
        if (!CanStartAdding) return;

        Selection.Clear();
        Selection.IsEnabled = false; // a click on a card now puts it in or takes it out
        AddText = "";
        IsAdding = true;
        Show();
        Scroll(0);
        AddingStarted?.Invoke();
    }

    [RelayCommand]
    public void StopAdding()
    {
        if (!IsAdding) return;

        foreach (var card in _titles.Concat(_wanted)) card.IsSelected = false;
        IsAdding = false;
        AddText = "";
        Selection.IsEnabled = true;
        Show();
        Scroll(0);
    }

    partial void OnSelectedSortChanged(CollectionSortOption value)
    {
        OnPropertyChanged(nameof(CanReorder));
        Show();
    }

    /// <summary>
    /// What a drag that starts on this item carries: the item, or every selected card of its group when it is one of
    /// several selected. Nothing while titles are being added. In the Name sort it can be dropped only on the strip.
    /// </summary>
    public IReadOnlyList<PosterItemViewModel> Carried(PosterItemViewModel item)
    {
        if (!IsLoaded || IsAdding || GroupOf(item) is not { } group) return [];

        return item is PosterCardViewModel card && Selection.Count > 1 && Selection.Contains(card)
            ? group.Where(i => i is PosterCardViewModel c && Selection.Contains(c)).ToList()
            : [item];
    }

    /// <summary>
    /// Moves the items, in the order they have, to before the item now at <paramref name="index"/> of their group. The
    /// group's count is its end. The page shows the new order at once and the library stores it.
    /// </summary>
    public void Move(IReadOnlyList<PosterItemViewModel> carried, int index)
    {
        if (carried.Count == 0 || !CanReorder || GroupOf(carried[0]) is not { } group) return;

        var moving = carried.ToHashSet();
        var order = group.Where(i => !moving.Contains(i)).ToList();
        order.InsertRange(group.Take(Math.Clamp(index, 0, group.Count)).Count(i => !moving.Contains(i)), group.Where(moving.Contains));
        if (order.SequenceEqual(group)) return;

        Action<ICollectionLibrary> store;
        if (_openId is not { } id)
        {
            var byTile = _collections.ToDictionary(c => (PosterItemViewModel)c.Tile);
            _collections = order.Select(tile => byTile[tile]).ToList();
            var ids = _collections.Select(c => c.Tile.Id).ToList();
            store = library => library.ReorderCollections(ids);
        }
        else
        {
            var cards = order.Cast<PosterCardViewModel>().ToList();
            var saved = ReferenceEquals(group, Saved);
            _collections = _collections
                .Select(c => c.Tile.Id != id ? c : saved ? c with { Saved = cards } : c with { Titles = cards })
                .ToList();
            if (saved && _library is IOwnerLibrary owner) // only the owner has a watchlist
            {
                var refs = cards.Select(CardMenu.SavedOf).OfType<SavedRef>().ToList();
                store = _ => owner.ReorderSavedInCollection(id, refs);
            }
            else
            {
                var titleIds = cards.Select(c => c.TitleId).ToList();
                store = library => library.ReorderCollection(id, titleIds);
            }
        }

        CollectionUpdate.Apply(group, order);
        _ = BackgroundWrite.RunAsync(_hub, "store the new order", () => store(_library));
    }

    /// <summary>Over the cards while one is dragged in the Name sort. Null in the custom sort.</summary>
    public string? SortHint => CanReorder ? null : $"Choose Custom sorting to rearrange {(IsOpen ? "titles" : "collections")}";

    /// <summary>
    /// What titles dragged in an open collection can be dropped on: out of this collection, a new collection, then the
    /// other collections by name. Tiles have none.
    /// </summary>
    public IReadOnlyList<DropTarget> DropTargets(IReadOnlyList<PosterItemViewModel> carried) => _openId is { } id
        ?
        [
            new DropTarget(id, RemoveEntry, Removes: true),
            new DropTarget(null, "New collection"),
            .. DropTarget.For(_menu.Collections.Where(c => c.Id != id), carried),
        ]
        : [];

    /// <summary>
    /// Adds the dropped titles to the collection, or takes them out of the open one or of one that holds them all. A new
    /// one asks for its name first.
    /// </summary>
    public Task DropOnAsync(DropTarget target, IReadOnlyList<PosterItemViewModel> items)
    {
        var cards = items.OfType<PosterCardViewModel>().ToList();
        if (cards.Count == 0) return Task.CompletedTask;
        if (target.Id is not { } id) return _menu.NewCollectionAsync(cards, this);

        return _menu.SetMembershipAsync(id, cards, target.Adds, this);
    }

    private BulkObservableCollection<PosterItemViewModel>? GroupOf(PosterItemViewModel item) =>
        Items.Contains(item) ? Items : Saved.Contains(item) ? Saved : null;

    partial void OnAddTextChanged(string value)
    {
        if (IsAdding) Show();
    }

    private void Scroll(double offset)
    {
        ScrollOffset = offset;
        ScrollRequested?.Invoke(offset);
    }

    // The open collection may have been renamed or deleted.
    private void FollowOpenCollection()
    {
        if (_openId is not { } id) return;

        if (_collections.FirstOrDefault(c => c.Tile.Id == id) is { } collection) CollectionName = collection.Tile.Name;
        else CloseCollection();
    }

    // Thread pool. A title is one card wherever it shows: in its collections and among the titles to add.
    private Data Load(IReadOnlyDictionary<string, PosterCardViewModel> known, IReadOnlyDictionary<int, CollectionTileViewModel> tiles)
    {
        var titles = PosterCards.Build(
            _library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false)
                .Concat(_library.Titles(TitleKind.Show, TitleSort.Name, includeHidden: false))
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            known, TitleCardOf);
        var entries = (_watchlist?.Entries() ?? []).Where(e => e.LibraryTitleId is null)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var wanted = PosterCards.Build(entries, known, WantedCardOf);

        // Titles that left the library stay in their collections: archived ones, and ones only the collection keeps.
        var stored = _library.Collections(includeHidden: false);
        var cards = PosterCards.Index(titles);
        var kept = PosterCards.Build(
            stored.SelectMany(c => c.Titles).DistinctBy(t => t.TitleId).Where(t => !cards.ContainsKey($"t{t.TitleId}")).ToList(), known, KeptCardOf);
        foreach (var card in kept) cards.Add(card.Key, card);
        var wantedBy = entries.Zip(wanted).ToDictionary(pair => new SavedRef(pair.First.TmdbId, pair.First.Kind));
        var collections = stored
            .Select(collection =>
            {
                var inside = collection.Titles.Select(t => cards.GetValueOrDefault($"t{t.TitleId}")).OfType<PosterCardViewModel>().ToList();
                // A watchlist title taken off the watchlist is no longer anywhere to show.
                var saved = collection.Saved.Where(wantedBy.ContainsKey).Select(s => wantedBy[s]).ToList();
                var tile = CollectionTileViewModel.For(
                    collection, _posters, t => OpenCollection(t.Id), saved.Select(p => p.First).ToList(), tiles.GetValueOrDefault(collection.Id));
                tile.Menu ??= () => _menu.ForCollection(tile, this, TitlesOf(tile.Id));
                return new Loaded(tile, inside, saved.Select(p => p.Second).ToList(), collection.Look, collection.Filter);
            })
            .ToList();
        return new Data(collections, titles, wanted, kept, FilterOptions.From(titles.Select(c => c.Subject!)));
    }

    private IReadOnlyList<PosterCardViewModel> TitlesOf(int id) =>
        _collections.FirstOrDefault(c => c.Tile.Id == id) is { } collection ? [.. collection.Titles, .. collection.Saved] : [];

    private PosterCardViewModel TitleCardOf(TitleCard title) => TitleCardOf(title, null);

    private PosterCardViewModel KeptCardOf(TitleCard title) =>
        TitleCardOf(title, title.Archive is null ? TitleViewModel.NotInLibraryTag : ArchiveActions.Archived);

    private PosterCardViewModel TitleCardOf(TitleCard title, string? note)
    {
        var card = PosterCardViewModel.For(title, _posters, Click, waiting: _hub.Current.IdentificationPause, note: note)
            .Limit(_ratings, RatingPlace.Cards);
        card.Menu = () => MenuOf(card);
        return card;
    }

    private PosterCardViewModel WantedCardOf(WatchlistEntry entry)
    {
        var card = PosterCardViewModel.For(entry, _posters, Click, _ => { }).Limit(_ratings, RatingPlace.Cards);
        card.Menu = () => MenuOf(card);
        return card;
    }

    // A click on a card: its page, or while adding, in or out of the collection.
    private void Click(PosterCardViewModel card)
    {
        if (IsAdding) Toggle(card);
        else if (card.Source is WatchlistEntry entry) _openOnline(entry.TmdbId, entry.Kind);
        else _openTitle(card.TitleId);
    }

    // The card is ticked at once. The library's change event reloads the page with what was stored.
    private void Toggle(PosterCardViewModel card)
    {
        if (_openId is not { } id) return;

        var member = !card.IsSelected;
        card.IsSelected = member;
        _ = _menu.ToggleMembershipAsync(id, card, member, RefreshAsync);
    }

    private IReadOnlyList<MenuEntry> MenuOf(PosterCardViewModel card)
    {
        if (IsAdding) return [];
        if (Selection.Count > 1 && Selection.Contains(card)) return SelectionEntries(Selection.Selected());

        IReadOnlyList<PosterCardViewModel> cards = [card];
        var entries = card.Source is WatchlistEntry
            ? MenuEntry.Grouped(
                [new MenuEntry("Open", () => { Click(card); return Task.CompletedTask; })], _menu.RateEntries(card), _menu.CollectionEntries(cards, this)).ToList()
            : _menu.ForCard(card, this).ToList();
        return WithRemove(entries, cards);
    }

    // What the selection bar offers. Watchlist titles have no files, so a selection with one offers only the collection entries.
    private IReadOnlyList<MenuEntry> SelectionEntries(IReadOnlyList<PosterCardViewModel> cards)
    {
        if (cards.Count == 0) return [];

        var entries = cards.Any(c => c.Source is WatchlistEntry)
            ? _menu.CollectionEntries(cards, this).ToList()
            : _menu.ForSelection(cards, this).ToList();
        return WithRemove(entries, cards);
    }

    // "Remove from collection" goes right after "Add to collection".
    private List<MenuEntry> WithRemove(List<MenuEntry> entries, IReadOnlyList<PosterCardViewModel> cards)
    {
        if (_openId is not { } id) return entries;

        var at = entries.FindIndex(e => e.Submenu is not null && e.Header == "Add to collection");
        entries.Insert(at < 0 ? entries.Count : at + 1, new MenuEntry(RemoveEntry, () => _menu.SetMembershipAsync(id, cards, member: false, this)));
        return entries;
    }

    private void Show()
    {
        IReadOnlyList<PosterItemViewModel> items;
        IReadOnlyList<PosterItemViewModel> saved;
        if (_openId is not { } id || _collections.FirstOrDefault(c => c.Tile.Id == id) is not { } open)
        {
            items = ByName(_collections.Select(c => c.Tile));
            saved = [];
        }
        else if (IsAdding)
        {
            var text = AddText.Trim();
            bool Matches(PosterCardViewModel card) => text.Length == 0 || card.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
            var inside = open.Titles.Concat(open.Saved).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var card in _titles.Concat(_wanted)) card.IsSelected = inside.Contains(card.Key);
            items = _titles.Where(Matches).ToList();
            saved = _wanted.Where(Matches).ToList();
        }
        else
        {
            items = ByName(open.Titles);
            saved = ByName(open.Saved);
        }

        var changed = false;
        if (!PosterCards.SameCards(Items, items))
        {
            CollectionUpdate.Apply(Items, items);
            changed = true;
        }

        if (!PosterCards.SameCards(Saved, saved))
        {
            CollectionUpdate.Apply(Saved, saved);
            changed = true;
        }

        // While adding, the ticks say what is in the collection, and the selection is off.
        if (changed && !IsAdding) Selection.Sync();
        OnPropertyChanged(nameof(HasSaved));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(HasEmptyHint));
    }

    // The items as stored, which is the custom order, or by name when that sort is chosen.
    private IReadOnlyList<PosterItemViewModel> ByName(IEnumerable<PosterItemViewModel> items) =>
        SelectedSort.Sort == CollectionSort.Name ? items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList() : items.ToList();

    /// <param name="Titles">Its library titles, in the custom order.</param>
    /// <param name="Saved">Its watchlist titles, in the custom order.</param>
    private sealed record Loaded(
        CollectionTileViewModel Tile, IReadOnlyList<PosterCardViewModel> Titles, IReadOnlyList<PosterCardViewModel> Saved,
        CollectionLook Look, TitleFilter? Filter);

    /// <param name="Titles">Every library title, by name.</param>
    /// <param name="Wanted">Every watchlist title whose files are not in the library, by name.</param>
    /// <param name="Kept">The titles in collections that are not in the library: archived, or kept by the collection alone.</param>
    /// <param name="Options">What Auto-add offers: only values that some library title has.</param>
    private sealed record Data(
        IReadOnlyList<Loaded> Collections, IReadOnlyList<PosterCardViewModel> Titles, IReadOnlyList<PosterCardViewModel> Wanted,
        IReadOnlyList<PosterCardViewModel> Kept, FilterOptions Options);
}
