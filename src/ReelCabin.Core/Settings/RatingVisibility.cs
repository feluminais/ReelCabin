using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Settings;

/// <summary>Where a rating shows. <see cref="Elsewhere"/> has no place switch of its own: a title's page, search, the watchlist.</summary>
public enum RatingPlace
{
    Elsewhere,
    ContinueWatching,
    RecentlyAdded,
    Movies,
    Shows,
}

/// <summary>
/// Which ratings are shown: a switch for each source and one for each place with cards. A rating shows when both of its
/// switches are on. Each source's icon, the label that names it beside a rating, has a switch too. Hidden ratings are
/// still fetched and stored.
/// </summary>
public sealed record RatingVisibility
{
    public static RatingVisibility All { get; } = new();

    public bool Tmdb { get; init; } = true;

    public bool Imdb { get; init; } = true;

    public bool TmdbIcon { get; init; } = true;

    public bool ImdbIcon { get; init; } = true;

    /// <summary>Draw the IMDb and TMDB badges with their official brand colours instead of monochrome outlines.</summary>
    public bool ColoredIcons { get; init; }

    public bool ShowVoteCounts { get; init; }

    /// <summary>The Home row and its full list.</summary>
    public bool ContinueWatching { get; init; } = true;

    /// <summary>The Home row and its full list.</summary>
    public bool RecentlyAdded { get; init; } = true;

    /// <summary>The Movies grid and its collections.</summary>
    public bool Movies { get; init; } = true;

    /// <summary>The Shows grid and its collections.</summary>
    public bool Shows { get; init; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowsAnySource => Tmdb || Imdb;

    /// <summary>The source whose icon goes beside a rating. Null where it is switched off or no source is recorded.</summary>
    public RatingSource? Icon(RatingSource? source) =>
        source == RatingSource.Tmdb && TmdbIcon || source == RatingSource.Imdb && ImdbIcon ? source : null;

    /// <summary>The ratings that show in <paramref name="place"/>, each marked when it goes without an icon.</summary>
    public IReadOnlyList<RatingPick> Shown(IEnumerable<RatingPick> ratings, RatingPlace place = RatingPlace.Elsewhere) =>
        ratings.Where(r => Allows(r.Source, place)).Select(r => r with
        {
            HideIcon = r.HideIcon || Icon(r.Source) is null,
            ColoredIcon = ColoredIcons,
            Votes = ShowVoteCounts ? r.Votes : 0,
        }).ToList();

    /// <summary>A rating with no source recorded is TMDB's.</summary>
    public bool Allows(RatingSource? source, RatingPlace place = RatingPlace.Elsewhere) =>
        (source == RatingSource.Imdb ? Imdb : Tmdb) && place switch
        {
            RatingPlace.ContinueWatching => ContinueWatching,
            RatingPlace.RecentlyAdded => RecentlyAdded,
            RatingPlace.Movies => Movies,
            RatingPlace.Shows => Shows,
            _ => true,
        };
}
