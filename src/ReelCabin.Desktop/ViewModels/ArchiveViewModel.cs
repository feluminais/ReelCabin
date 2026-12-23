using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The Archive page: the titles that left the library and are kept with their watch history. Read from the database alone.
/// </summary>
public sealed class ArchiveViewModel : CardPageViewModel
{
    private static readonly string[] Sorts = ["Archived", "Name", "Year"];

    private readonly IOwnerLibrary _library;
    private readonly PosterLoader _posters;
    private readonly Action<int> _openTitle;
    private readonly CardMenu _menu;
    private readonly RatingSwitches? _ratings;
    private readonly BackgroundQuery _query;
    private readonly FilterBarViewModel _filter = new(showSeen: true, showHiddenSwitch: true, minimumVotes: null);
    private readonly KindSwitchViewModel _kinds = new();
    private IReadOnlyList<PosterCardViewModel> _all = [];
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private int _sort;
    private bool _archivesDeleted;

    public ArchiveViewModel(
        IOwnerLibrary library, ActivityHub hub, PosterLoader posters, Action<int> openTitle, CardMenu menu, RatingSwitches? ratings = null)
        : base("Archive", canSelect: true)
    {
        _library = library;
        _posters = posters;
        _openTitle = openTitle;
        _menu = menu;
        _ratings = ratings;
        _query = new BackgroundQuery(hub, "the Archive", NoteLoadFailed);
        _filter.Changed += ApplyFilter;
        _filter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FilterBarViewModel.ShowHidden)) _ = RefreshAsync();
        };
        _kinds.Changed += ApplyFilter;
    }

    public override FilterBarViewModel Filter => _filter;

    public override KindSwitchViewModel Kinds => _kinds;

    public override IReadOnlyList<string> SortLabels => Sorts;

    /// <summary>Index into <see cref="CardPageViewModel.SortLabels"/>: archived last first, name, year.</summary>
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

    public override string EmptyTitle => _all.Count > 0 ? "Nothing matches" : "Nothing archived yet";

    public override string EmptyHint => _all.Count > 0 ? ""
        : _archivesDeleted ? "Titles move here when their files are deleted. To archive a title, right-click it and choose Move to Archive."
        : "To archive a title, right-click it and choose Move to Archive.";

    public override bool RefreshesWhileHidden => false;

    public override void Opened() => ArriveAfter(IsLoaded, RefreshAsync());

    protected override Task LoadFirstAsync() => IsLoaded ? Task.CompletedTask : RefreshAsync();

    public override Task RefreshAsync()
    {
        var sort = _sort;
        var includeHidden = _filter.ShowHidden;
        var known = _known;
        return _query.RunAsync(() => (Cards: Load(sort, includeHidden, known), _library.ArchivesDeleted), data =>
        {
            _known = PosterCards.Index(data.Cards);
            _filter.Offer(FilterOptions.From(data.Cards.Select(c => c.Subject!)));
            _all = data.Cards;
            _archivesDeleted = data.ArchivesDeleted;
            IsLoaded = true;
            ApplyFilter();
        });
    }

    protected override IReadOnlyList<MenuEntry> SelectionEntries(IReadOnlyList<PosterCardViewModel> cards) => _menu.ForSelection(cards, this);

    // Thread pool.
    private List<PosterCardViewModel> Load(int sort, bool includeHidden, IReadOnlyDictionary<string, PosterCardViewModel> known)
    {
        var titles = _library.Archived(includeHidden); // the last archived first
        var sorted = sort switch
        {
            1 => titles.OrderBy(t => t.Card.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            2 => titles.OrderByDescending(t => t.Card.Year ?? int.MinValue).ThenBy(t => t.Card.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            _ => titles,
        };
        return PosterCards.Build(sorted, known, Card);
    }

    private PosterCardViewModel Card(ArchivedTitle title)
    {
        var card = PosterCardViewModel.For(title, _posters, c => _openTitle(c.TitleId))
            .Limit(_ratings?.Current ?? RatingVisibility.All, RatingPlace.Cards);
        // Inside a selection of several, the menu acts on all of them.
        card.Menu = () => Selection.Count > 1 && Selection.Contains(card)
            ? _menu.ForSelection(Selection.Selected(), this)
            : _menu.ForCard(card, this);
        return card;
    }

    private void ApplyFilter()
    {
        var filter = _filter.Current with { Kind = _kinds.Kind };
        Show(_all.Where(c => filter.Matches(c.Subject!)).ToList());
    }
}
