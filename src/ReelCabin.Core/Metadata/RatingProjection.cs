using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata;

/// <summary>A rating and whose it is.</summary>
/// <param name="HideIcon">The source's icon is switched off.</param>
public readonly record struct RatingPick(double Value, RatingSource Source, bool HideIcon = false, bool IsEdited = false)
{
    public int Votes { get; init; }

    /// <summary>Draw the source icon with its brand colours instead of an outline.</summary>
    public bool ColoredIcon { get; init; }

    /// <summary>The source to label the rating with. Null for no icon.</summary>
    public RatingSource? Icon => HideIcon ? null : Source;
}

/// <summary>
/// Chooses which rating a model shows first. The cache keeps both the TMDB and the IMDb value. This picks one when a
/// model is read, so changing the choice needs no fetch. The chosen source leads when it has a rating, the other one
/// otherwise, so a title only one source rated still shows that rating. The model keeps both values, and
/// <c>RatingFrom</c> says whose <c>Rating</c> is.
/// </summary>
public static class RatingProjection
{
    /// <summary>The rating shown first: <paramref name="lead"/>'s when it has one, else the other one's. Null when neither has one.</summary>
    public static RatingPick? Pick(double? tmdb, double? imdb, RatingSource lead) => lead == RatingSource.Imdb
        ? imdb is { } i ? new RatingPick(i, RatingSource.Imdb) : tmdb is { } t ? new RatingPick(t, RatingSource.Tmdb) : null
        : tmdb is { } t2 ? new RatingPick(t2, RatingSource.Tmdb) : imdb is { } i2 ? new RatingPick(i2, RatingSource.Imdb) : null;

    /// <summary>Every rating there is, the one shown first leading.</summary>
    public static IReadOnlyList<RatingPick> Both(double? tmdb, double? imdb, RatingSource lead)
    {
        if (Pick(tmdb, imdb, lead) is not { } first) return [];

        var second = first.Source == RatingSource.Imdb ? tmdb : imdb;
        return second is { } value
            ? [first, new RatingPick(value, first.Source == RatingSource.Imdb ? RatingSource.Tmdb : RatingSource.Imdb)]
            : [first];
    }

    /// <summary>
    /// Every rating of a title as a model carries it: <paramref name="shown"/>, from <paramref name="from"/>, and the
    /// value of each source. The shown one leads. A model without the two values has only the shown one, with no icon
    /// when its source isn't recorded.
    /// </summary>
    public static IReadOnlyList<RatingPick> Of(double? shown, RatingSource? from, double? tmdb, double? imdb,
        int tmdbVotes = 0, int imdbVotes = 0)
    {
        var both = Both(tmdb, imdb, from ?? RatingSource.Tmdb);
        if (both.Count == 0 && shown is { } value) both = [new RatingPick(value, from ?? RatingSource.Tmdb, HideIcon: from is null)];
        if (tmdbVotes <= 0 && imdbVotes <= 0) return both;

        return both.Select(pick => pick with { Votes = pick.Source == RatingSource.Imdb ? imdbVotes : tmdbVotes }).ToList();
    }

    public static TitleDetails Apply(TitleDetails details, RatingSource lead)
    {
        var tmdb = details.TmdbValue;
        var pick = Pick(tmdb, details.ImdbRating, lead);
        return details with { Rating = pick?.Value, RatingFrom = pick?.Source, TmdbRating = tmdb };
    }

    /// <summary>The details as a source gives them, for storing: <c>Rating</c> is TMDB's again.</summary>
    public static TitleDetails Raw(TitleDetails details) =>
        details.RatingFrom is null ? details : details with { Rating = details.TmdbRating, TmdbRating = null, RatingFrom = null };

    public static SeasonDetails Apply(SeasonDetails season, RatingSource lead) => season with
    {
        Episodes = season.Episodes.Select(e =>
        {
            var tmdb = e.TmdbValue;
            var tmdbVotes = e.RatingFrom == RatingSource.Imdb ? 0 : e.VoteCount;
            var pick = Pick(tmdb, e.ImdbRating, lead);
            return e with
            {
                Rating = pick?.Value,
                RatingFrom = pick?.Source,
                TmdbRating = tmdb,
                VoteCount = pick?.Source == RatingSource.Imdb ? e.ImdbVotes : tmdbVotes,
            };
        }).ToList(),
    };

    /// <param name="imdbRating">The IMDb rating of the candidate's title when the cache already knows it. No request is made for it.</param>
    public static SearchCandidate Apply(SearchCandidate candidate, double? imdbRating, RatingSource lead, int imdbVotes = 0)
    {
        var tmdb = candidate.RatingFrom is null ? candidate.Rating : candidate.TmdbRating;
        var imdb = imdbRating ?? candidate.ImdbRating;
        var pick = Pick(tmdb, imdb, lead);
        return candidate with
        {
            Rating = pick?.Value, RatingFrom = pick?.Source, TmdbRating = tmdb, ImdbRating = imdb,
            ImdbVotes = imdbRating is not null ? imdbVotes : candidate.ImdbVotes,
        };
    }
}
