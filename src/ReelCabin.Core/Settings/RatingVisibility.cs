using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Settings;

/// <summary>
/// Where a rating shows. <see cref="Elsewhere"/> is everything that is not a card: a title's page, search, the episode
/// graph. <see cref="Cards"/> is cards with no place switch of their own: Upcoming, collections, Saved, a person's page,
/// "More like this", online results.
/// </summary>
public enum RatingPlace
{
    Elsewhere,
    ContinueWatching,
    RecentlyAdded,
    Movies,
    Shows,
    Cards,
}

/// <summary>
/// Which ratings are shown. Cards and everything else each have a switch for each source, for each source's icon (the
/// label that names it beside a rating) and for the vote counts, and each place with cards has one more: a rating shows
/// when the switches of its place are on. Hidden ratings are still fetched and stored.
/// </summary>
public sealed record RatingVisibility
{
    public static RatingVisibility All { get; } = new();

    /// <summary>TMDB's ratings outside cards.</summary>
    public bool Tmdb { get; init; } = true;

    /// <summary>IMDb's ratings outside cards.</summary>
    public bool Imdb { get; init; } = true;

    /// <summary>TMDB's ratings on cards. Unset in settings saved before cards had their own switch: they follow <see cref="Tmdb"/>.</summary>
    public bool? CardTmdb { get; init; }

    /// <summary>IMDb's ratings on cards. Unset in settings saved before cards had their own switch: they follow <see cref="Imdb"/>.</summary>
    public bool? CardImdb { get; init; }

    /// <summary>The TMDB icon on cards.</summary>
    public bool TmdbIcon { get; init; } = true;

    /// <summary>The IMDb icon on cards.</summary>
    public bool ImdbIcon { get; init; } = true;

    /// <summary>The TMDB icon outside cards. Unset in settings saved before it had its own switch: it follows <see cref="TmdbIcon"/>.</summary>
    public bool? PageTmdbIcon { get; init; }

    /// <summary>The IMDb icon outside cards. Unset in settings saved before it had its own switch: it follows <see cref="ImdbIcon"/>.</summary>
    public bool? PageImdbIcon { get; init; }

    /// <summary>Draw the IMDb and TMDB badges with their official brand colours instead of monochrome outlines.</summary>
    public bool ColoredIcons { get; init; }

    /// <summary>Vote counts on cards.</summary>
    public bool ShowVoteCounts { get; init; }

    /// <summary>Vote counts outside cards. Unset in settings saved before they had their own switch: they follow <see cref="ShowVoteCounts"/>.</summary>
    public bool? PageVoteCounts { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool CardsShowTmdb => CardTmdb ?? Tmdb;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool CardsShowImdb => CardImdb ?? Imdb;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PagesShowTmdbIcon => PageTmdbIcon ?? TmdbIcon;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PagesShowImdbIcon => PageImdbIcon ?? ImdbIcon;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PagesShowVoteCounts => PageVoteCounts ?? ShowVoteCounts;

    /// <summary>The rating given on this PC, in the corner of a card's poster.</summary>
    public bool MyRating { get; init; } = true;

    /// <summary>The Home row and its full list.</summary>
    public bool ContinueWatching { get; init; } = true;

    /// <summary>The Home row and its full list.</summary>
    public bool RecentlyAdded { get; init; } = true;

    /// <summary>The Movies grid and its collections.</summary>
    public bool Movies { get; init; } = true;

    /// <summary>The Shows grid and its collections.</summary>
    public bool Shows { get; init; } = true;

    /// <summary>A source shows outside cards.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowsAnySource => Tmdb || Imdb;

    /// <summary>A source shows in <paramref name="place"/>.</summary>
    public bool ShowsAnySourceIn(RatingPlace place) => Allows(RatingSource.Tmdb, place) || Allows(RatingSource.Imdb, place);

    /// <summary>The source whose icon goes beside a rating on a card. Null where it is switched off or no source is recorded.</summary>
    public RatingSource? Icon(RatingSource? source) =>
        source == RatingSource.Tmdb && TmdbIcon || source == RatingSource.Imdb && ImdbIcon ? source : null;

    /// <summary>The ratings that show in <paramref name="place"/>, each marked when it goes without an icon.</summary>
    public IReadOnlyList<RatingPick> Shown(IEnumerable<RatingPick> ratings, RatingPlace place = RatingPlace.Elsewhere)
    {
        var card = place != RatingPlace.Elsewhere;
        var votes = card ? ShowVoteCounts : PagesShowVoteCounts;
        return ratings.Where(r => Allows(r.Source, place)).Select(r => r with
        {
            HideIcon = r.HideIcon || (card ? Icon(r.Source) : PageIcon(r.Source)) is null,
            ColoredIcon = ColoredIcons,
            Votes = votes ? r.Votes : 0,
        }).ToList();
    }

    /// <summary>A rating with no source recorded is TMDB's.</summary>
    public bool Allows(RatingSource? source, RatingPlace place = RatingPlace.Elsewhere)
    {
        var imdb = source == RatingSource.Imdb;
        return place == RatingPlace.Elsewhere ? imdb ? Imdb : Tmdb : IsOn(place) && (imdb ? CardsShowImdb : CardsShowTmdb);
    }

    /// <summary>The rating given on this PC shows on the cards of <paramref name="place"/>.</summary>
    public bool AllowsMine(RatingPlace place) => MyRating && IsOn(place);

    private bool IsOn(RatingPlace place) => place switch
    {
        RatingPlace.ContinueWatching => ContinueWatching,
        RatingPlace.RecentlyAdded => RecentlyAdded,
        RatingPlace.Movies => Movies,
        RatingPlace.Shows => Shows,
        _ => true,
    };

    private RatingSource? PageIcon(RatingSource? source) =>
        source == RatingSource.Tmdb && PagesShowTmdbIcon || source == RatingSource.Imdb && PagesShowImdbIcon ? source : null;
}
