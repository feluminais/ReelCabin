using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The Saved page (the watchlist): saved movies and shows in one poster grid, read from the database alone.</summary>
public sealed class WatchlistViewModel : CardPageViewModel
{
    public const string RemoveEntry = "Remove from Saved";

    private static readonly string[] Sorts = ["Date added", "Name", "Year", "Rating"];

    private readonly IWatchlist _watchlist;
    private readonly ActivityHub _hub;
    private readonly PosterLoader _posters;
    private readonly Action<int> _openTitle;
    private readonly Action<int, TitleKind> _openOnline;
    private readonly BackgroundQuery _query;
    private readonly RatingSwitches? _ratings;
    private readonly CardMenu? _menu;
    private readonly FilterBarViewModel _filter = new(showType: true, showDownloaded: true);
    private IReadOnlyList<PosterCardViewModel> _all = [];
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private int _sort;

    public WatchlistViewModel(
        IWatchlist watchlist, ActivityHub hub, PosterLoader posters, Action<int> openTitle, Action<int, TitleKind> openOnline,
        RatingSwitches? ratings = null, CardMenu? menu = null)
        : base("Saved", canSelect: true)
    {
        _ratings = ratings;
        _menu = menu;
        _watchlist = watchlist;
        _hub = hub;
        _posters = posters;
        _openTitle = openTitle;
        _openOnline = openOnline;
        _query = new BackgroundQuery(hub, "Saved", NoteLoadFailed);
        _filter.Changed += ApplyFilter;
    }

    public override FilterBarViewModel Filter => _filter;

    public override IReadOnlyList<string> SortLabels => Sorts;

    /// <summary>Index into <see cref="CardPageViewModel.SortLabels"/>: newest first, name, year, rating.</summary>
    public override int SortIndex
    {
        get => _sort;
        set
        {
            if (value < 0 || value == _sort) return; // a list reports -1 while it is rebuilt

            _sort = value;
            OnPropertyChanged();
            _ = RefreshAsync();
        }
    }

    public override string EmptyTitle => _all.Count > 0 ? "Nothing matches" : "Nothing saved yet";

    public override string EmptyHint => _all.Count > 0 ? "" : "Press Ctrl+F, open a title and save it.";

    public override bool RefreshesWhileHidden => false;

    public override void Opened() => ArriveAfter(IsLoaded, RefreshAsync());

    protected override Task LoadFirstAsync() => IsLoaded ? Task.CompletedTask : RefreshAsync();

    public override Task RefreshAsync()
    {
        var sort = _sort;
        var known = _known;
        return _query.RunAsync(() => Load(sort, known), data =>
        {
            _known = PosterCards.Index(data.Cards);
            _filter.Offer(data.Options);
            _all = data.Cards;
            IsLoaded = true;
            ApplyFilter();
        });
    }

    protected override IReadOnlyList<MenuEntry> SelectionEntries(IReadOnlyList<PosterCardViewModel> cards) =>
        MenuEntry.Grouped(
            _menu?.CollectionEntries(cards, this) ?? [],
            [
                new MenuEntry(RemoveEntry, async () =>
                {
                    await RemoveAsync(cards);
                    await AfterEditAsync([.. cards]);
                }),
            ]);

    // Thread pool.
    private (IReadOnlyList<PosterCardViewModel> Cards, FilterOptions Options) Load(
        int sort, IReadOnlyDictionary<string, PosterCardViewModel> known)
    {
        var entries = _watchlist.Entries(); // newest first
        var sorted = sort switch
        {
            1 => entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            2 => entries.OrderByDescending(e => e.Year ?? int.MinValue).ToList(),
            3 => entries.OrderByDescending(e => e.Rating ?? double.MinValue).ToList(),
            _ => entries,
        };
        var cards = PosterCards.Build(sorted, known, Card);
        return (cards, FilterOptions.From(sorted.Select(FilterSubject.Of)));
    }

    private PosterCardViewModel Card(WatchlistEntry entry)
    {
        var card = PosterCardViewModel.For(entry, _posters, _ => Open(entry), removed => _ = RemoveAsync([removed]))
            .Limit(_ratings?.Current ?? RatingVisibility.All, RatingPlace.Cards);
        // Inside a selection of several, the menu acts on all of them.
        card.Menu = () => Selection.Count > 1 && Selection.Contains(card)
            ? SelectionEntries(Selection.Selected())
            : MenuEntry.Grouped(
                [
                    new MenuEntry("Open", () =>
                    {
                        Open(entry);
                        return Task.CompletedTask;
                    }),
                ],
                _menu?.CollectionEntries([card], this) ?? [],
                [new MenuEntry(RemoveEntry, () => RemoveAsync([card]))]);
        return card;
    }

    private void Open(WatchlistEntry entry)
    {
        if (entry.LibraryTitleId is { } id) _openTitle(id);
        else _openOnline(entry.TmdbId, entry.Kind);
    }

    // The library's change event reloads the page.
    private Task RemoveAsync(IReadOnlyList<PosterCardViewModel> cards) => RemoveAsync(_watchlist, _hub, _menu?.Notice, cards);

    /// <summary>Takes the cards' saved titles off the watchlist, with an Undo for those that went.</summary>
    internal static async Task RemoveAsync(
        IWatchlist watchlist, ActivityHub hub, UndoNoticeViewModel? notice, IReadOnlyList<PosterCardViewModel> cards)
    {
        var entries = cards.Select(c => c.Source).OfType<WatchlistEntry>().ToList();
        var removed = new List<RemovedSave>();
        await BackgroundWrite.RunAsync(hub, "remove it from Saved", () =>
        {
            foreach (var entry in entries)
            {
                if (watchlist.Remove(entry.TmdbId, entry.Kind) is { } save) removed.Add(save);
            }
        });
        if (removed.Count == 0) return;

        notice?.Show($"{CardMenu.Named(cards)} removed from Saved", () =>
            BackgroundWrite.RunAsync(hub, "put it back in Saved", () => removed.ForEach(watchlist.Restore)));
    }

    private void ApplyFilter()
    {
        var filter = _filter.Current;
        Show(_all.Where(c => filter.Matches(c.Subject!)).ToList());
    }
}
