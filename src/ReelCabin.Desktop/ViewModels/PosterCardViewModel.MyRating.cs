using System.Globalization;
using ReelCabin.Addons;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The rating given on this PC to the card's title, or to the episode of a card on the My ratings page.</summary>
public sealed partial class PosterCardViewModel
{
    /// <summary>A card of the My ratings page that no library card stands for: an episode, or a title without files.</summary>
    /// <param name="title">The show in the library whose episode it is.</param>
    public static PosterCardViewModel For(Rating rating, TitleCard? title, PosterLoader loader, Action<PosterCardViewModel> open)
    {
        var key = rating.Key;
        return new(rating, Invariant($"r{key.Kind}{key.TitleId}-{key.Season}-{key.Episode}"), title?.TitleId ?? 0, null, title?.Name ?? rating.Name,
            key.Episode is not null
                ? rating.EpisodeName
                : Join(rating.Year?.ToString(CultureInfo.InvariantCulture), TitleViewModel.NotInLibraryTag),
            null, title?.PosterPath ?? rating.PosterPath, 0, false, loader, open)
        {
            Kind = key.Kind == RatedKind.Movie ? TitleKind.Movie : TitleKind.Show,
        };
    }

    /// <summary>What a rating of this card is a rating of. Null for a title no source knows, and for a picture.</summary>
    public RatingTarget? Rated => Source switch
    {
        TitleCard title => TargetOf(title),
        ArchivedTitle archived => TargetOf(archived.Card),
        UpcomingEpisode coming => TargetOf(coming.Show),
        ContinueItem { TmdbId: { } id } item => new(RatingTarget.KeyOf(item.Kind, id), item.TitleName, item.Year, item.PosterPath),
        WatchlistEntry entry => new(RatingTarget.KeyOf(entry.Kind, entry.TmdbId), entry.Name, entry.Year, entry.PosterPath),
        SearchCandidate found => new(RatingTarget.KeyOf(found.Kind, found.TmdbId), found.Name, found.Year, found.PosterPath),
        Rating rating => new(rating.Key, rating.Name, rating.Year, rating.PosterPath, rating.EpisodeName),
        _ => null,
    };

    private static RatingTarget? TargetOf(TitleCard title) =>
        title.TmdbId is { } id ? new(RatingTarget.KeyOf(title.Kind, id), title.Name, title.Year, title.PosterPath) : null;

    /// <summary>The rating, for the sort and the filter. Null without one.</summary>
    public int? MyRating { get; private set; }

    /// <summary>The rating in the poster's corner. Null without one, and where it is switched off.</summary>
    public string? MyRatingBadge { get; private set; }

    public bool HasMyRatingBadge => MyRatingBadge is not null;

    /// <summary>The ratings of a card in <paramref name="place"/>: see the other one, and the rating given on this PC.</summary>
    /// <param name="switches">What is shown. Null shows all.</param>
    internal PosterCardViewModel Limit(RatingSwitches? switches, RatingPlace place)
    {
        Limit(switches?.Current ?? RatingVisibility.All, place);
        if (switches?.Mine is { } mine) ShowMine(mine.Of(Rated?.Key), switches.Current.AllowsMine(place));
        return this;
    }

    internal void ShowMine(int? rating, bool badge)
    {
        MyRating = rating;
        MyRatingBadge = badge && rating is { } value ? MyRatingViewModel.Format(value) : null;
    }
}
