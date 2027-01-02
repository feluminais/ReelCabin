using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The rating given on this PC to the page's title, and to the episodes it lists.</summary>
public sealed partial class TitleViewModel
{
    private int? _year;

    /// <summary>The title's rating. Null while titles can't be rated, and for a title no source knows.</summary>
    [ObservableProperty]
    public partial MyRatingViewModel? MyRating { get; private set; }

    /// <summary>Asked on every load, which a rating given anywhere starts too.</summary>
    private void SyncMyRatings()
    {
        var target = _refreshTmdbId is { } id
            ? new RatingTarget(RatingTarget.KeyOf(_refreshKind, id), Header.Name, _year, _posterPath)
            : null;
        if (target is null || _s.Ratings?.Mine is not { } mine) MyRating = null;
        else if (MyRating is { } shown && shown.Target == target) shown.Sync();
        else MyRating = new MyRatingViewModel(mine, target, _s.Notice);

        var episodes = target?.Key.Kind == ReelCabin.Addons.RatedKind.Show ? _s.Ratings?.MineForEpisodes : null;

        foreach (var item in _items.Values.OfType<EpisodeItem>())
        {
            item.ShowMyRating(
                target is not null && episodes is not null && item.Code is not null // an episode's row, not a part's
                    ? target with { Key = target.Key with { Season = item.SeasonNumber, Episode = item.Number }, EpisodeName = item.Name }
                    : null,
                episodes);
        }
    }

    internal IReadOnlyList<MenuEntry> RateMenu(EpisodeItem item) => [.. _s.RateEntry(item.Rated)];
}
