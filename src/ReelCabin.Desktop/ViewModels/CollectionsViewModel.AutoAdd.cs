using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Auto-add: the filters whose matches the open collection holds without anyone adding them.</summary>
public sealed partial class CollectionsViewModel
{
    private readonly Dictionary<int, TitleFilter> _picked = []; // by collection, the last pick that is not stored yet
    private bool _storing;

    /// <summary>The Filters panel of the open collection. A pick is stored at once.</summary>
    public FilterBarViewModel AutoAdd { get; } = new(showType: true, showSeen: true, minimumVotes: null, isAutoAdd: true);

    /// <summary>"Movies · Comedy · Unwatched" under the name. Null when the collection adds nothing by itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAutoAddLine), nameof(EmptyTitle), nameof(EmptyHint), nameof(HasEmptyHint))]
    public partial string? AutoAddLine { get; private set; }

    public bool ShowAutoAddLine => ShowCollectionActions && AutoAddLine is not null;

    private void StorePick()
    {
        if (_openId is not { } id) return;

        var filter = AutoAdd.Full;
        AutoAddLine = LineOf(filter);
        // A name half typed changes nothing yet.
        if (!_picked.ContainsKey(id) && Same(filter, FilterOf(id))) return;

        _picked[id] = filter;
        if (!_storing) _ = StorePicksAsync();
    }

    // One at a time and the last pick last, however fast they are made.
    private async Task StorePicksAsync()
    {
        _storing = true;
        try
        {
            while (_picked.Count > 0)
            {
                var (id, filter) = _picked.First();
                await _menu.SetCollectionFilterAsync(id, filter, RefreshAsync);
                await RefreshAsync(); // before the pick is forgotten: until then the panel is ahead of what is stored
                if (ReferenceEquals(_picked[id], filter)) _picked.Remove(id);
            }
        }
        finally
        {
            _storing = false;
        }

        FollowFilter();
    }

    /// <summary>Shows the open collection's filter, unless the panel shows it already or is ahead of it.</summary>
    private void FollowFilter(bool opening = false)
    {
        if (_openId is not { } id)
        {
            AutoAddLine = null;
            return;
        }

        var filter = _picked.GetValueOrDefault(id) ?? FilterOf(id);
        if (opening || !Same(AutoAdd.Full, filter)) AutoAdd.Show(filter);
        AutoAddLine = LineOf(filter);
    }

    private TitleFilter? FilterOf(int id) => _collections.FirstOrDefault(c => c.Tile.Id == id)?.Filter;

    private static bool Same(TitleFilter one, TitleFilter? other) => one.ToJson() == (other ?? new TitleFilter()).ToJson();

    private static string? LineOf(TitleFilter? filter) =>
        filter is { IsEmpty: false } ? string.Join(" · ", FilterBarViewModel.Describe(filter)) : null;

    // The vote range is offered for each source whose ratings Movies or Shows has on and that some title has a count from.
    private void OfferFilters(FilterOptions options, IReadOnlyList<PosterCardViewModel> titles)
    {
        var visible = _ratings?.Current ?? RatingVisibility.All;
        bool Offers(RatingSource source) => visible.Allows(source, RatingPlace.Movies) || visible.Allows(source, RatingPlace.Shows);
        AutoAdd.Offer(options);
        AutoAdd.OfferCredits(
            parts: false,
            Offers(RatingSource.Imdb) && titles.Any(c => c.Source is TitleCard { ImdbVotes: > 0 }),
            Offers(RatingSource.Tmdb) && titles.Any(c => c.Source is TitleCard { TmdbVotes: > 0 }),
            _ratings?.Lead ?? RatingSource.Tmdb);
    }
}
