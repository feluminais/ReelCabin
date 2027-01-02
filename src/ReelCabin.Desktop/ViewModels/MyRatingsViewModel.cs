using ReelCabin.Addons;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The My ratings page: every title and episode rated on this PC, in the library or not. The sidebar lists it while the
/// addon that keeps the ratings is on.
/// </summary>
public sealed class MyRatingsViewModel : CardPageViewModel
{
    private static readonly string[] Sorts = ["My rating", "Date rated", "Name", "Year"];

    private readonly TitleServices _s;
    private readonly CardMenu _menu;
    private readonly Action<int> _openTitle;
    private readonly Action<int, TitleKind> _openOnline;
    private readonly BackgroundQuery _query;
    private readonly KindSwitchViewModel _kinds = new(withEpisodes: true);
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private int _sort;

    public MyRatingsViewModel(TitleServices services, CardMenu menu, Action<int> openTitle, Action<int, TitleKind> openOnline)
        : base("My ratings")
    {
        _s = services;
        _menu = menu;
        _openTitle = openTitle;
        _openOnline = openOnline;
        _query = new BackgroundQuery(services.Hub, "My ratings", NoteLoadFailed);
        _kinds.Changed += () => _ = RefreshAsync();
    }

    public override KindSwitchViewModel Kinds => _kinds;

    public override IReadOnlyList<string> SortLabels => Sorts;

    /// <summary>Index into <see cref="CardPageViewModel.SortLabels"/>: highest first, newest rating first, name, year.</summary>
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

    public override string EmptyTitle => "Nothing rated yet";

    public override string EmptyHint => "Open a title, or right-click its card and choose Rate.";

    public override bool RefreshesWhileHidden => false;

    public override void Opened() => ArriveAfter(IsLoaded, RefreshAsync());

    protected override Task LoadFirstAsync() => IsLoaded ? Task.CompletedTask : RefreshAsync();

    public override Task RefreshAsync()
    {
        var (kind, onlyEpisodes, sort, known) = (_kinds.Kind, _kinds.OnlyEpisodes, _sort, _known);
        return _query.RunAsync(() => Load(kind, onlyEpisodes, sort, known), cards =>
        {
            _known = PosterCards.Index(cards);
            IsLoaded = true;
            Show(cards);
        });
    }

    private sealed record Rated(Rating Rating, TitleCard? Title)
    {
        public string Name => Title?.Name ?? Rating.Name;

        public int? Year => Title?.Year ?? Rating.Year;
    }

    // Thread pool.
    private List<PosterCardViewModel> Load(
        TitleKind? kind, bool onlyEpisodes, int sort, IReadOnlyDictionary<string, PosterCardViewModel> known)
    {
        if (_s.Ratings?.Mine is not { } mine) return [];

        var library = new[] { TitleKind.Movie, TitleKind.Show }
            .SelectMany(k => _s.Library.Titles(k, TitleSort.Name, includeHidden: true))
            .Where(t => t.TmdbId is not null)
            .GroupBy(t => RatingTarget.KeyOf(t.Kind, t.TmdbId!.Value))
            .ToDictionary(same => same.Key, same => same.First());
        var rated = mine.All
            .Where(r => onlyEpisodes ? IsEpisode(r) : kind is null || !IsEpisode(r) && KindOf(r) == kind)
            .Select(r => new Rated(r, library.GetValueOrDefault(r.Key with { Season = null, Episode = null })))
            .Where(r => r.Title is not { Hidden: true });
        // Equal ones by name, and the episodes of a show in their order.
        var sorted = (sort switch
            {
                0 => rated.OrderByDescending(r => r.Rating.Value),
                1 => rated.OrderByDescending(r => r.Rating.RatedAt),
                3 => rated.OrderByDescending(r => r.Year ?? int.MinValue),
                _ => rated.OrderBy(r => 0),
            })
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Rating.Key.Season ?? -1)
            .ThenBy(r => r.Rating.Key.Episode ?? -1)
            .ToList();
        return PosterCards.Build(sorted, known, Card);
    }

    private static bool IsEpisode(Rating rating) => rating.Key.Episode is not null;

    private static TitleKind KindOf(Rating rating) => rating.Key.Kind == RatedKind.Movie ? TitleKind.Movie : TitleKind.Show;

    private PosterCardViewModel Card(Rated rated)
    {
        var (rating, title) = (rated.Rating, rated.Title);
        PosterCardViewModel card;
        if (title is not null && !IsEpisode(rating))
        {
            card = PosterCardViewModel.For(title, _s.Posters, c => _openTitle(c.TitleId)).Limit(_s.Ratings, RatingPlace.Cards);
            card.Menu = () => _menu.ForCard(card, this);
        }
        else
        {
            card = PosterCardViewModel.For(rating, title, _s.Posters, _ => Open(rated));
            card.Menu = () => MenuEntry.Grouped(
                [
                    new MenuEntry("Open", () =>
                    {
                        Open(rated);
                        return Task.CompletedTask;
                    }),
                ],
                _menu.RateEntries(card));
        }

        card.ShowMine(rating.Value, badge: true); // the page is about them, so the switch for cards leaves them here
        return card;
    }

    private void Open(Rated rated)
    {
        if (rated.Title is { } title) _openTitle(title.TitleId);
        else _openOnline(rated.Rating.Key.TitleId, KindOf(rated.Rating));
    }
}
