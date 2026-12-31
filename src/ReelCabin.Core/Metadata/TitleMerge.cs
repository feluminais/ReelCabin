namespace ReelCabin.Core.Metadata;

/// <summary>What a title can lack that a second source may have, and how that source's answer completes it.</summary>
public static class TitleMerge
{
    /// <summary>
    /// The title lacks a description, a poster, its genres or its cast, and <paramref name="source"/> may have it: Wikidata
    /// has no posters. A missing runtime or director is no gap: the sources leave those out too often to spend a request on.
    /// </summary>
    public static bool HasGaps(TitleDetails title, TitleSource source) =>
        title.Overview is null || (title.PosterPath is null && source != TitleSource.Wikidata)
        || title.Facts is not { Genres.Count: > 0, Cast.Count: > 0 };

    /// <summary>
    /// <paramref name="title"/> with what it lacks taken from <paramref name="other"/>. Its key, kind, name, years,
    /// rating, seasons and whether it is still running stay its own.
    /// </summary>
    public static TitleDetails Fill(TitleDetails title, TitleDetails other)
    {
        var ownImdbRating = title.ImdbRating is not null;
        return title with
        {
            Overview = title.Overview ?? other.Overview,
            OverviewUrl = title.Overview is null ? other.OverviewUrl : title.OverviewUrl,
            PosterPath = title.PosterPath ?? other.PosterPath,
            RuntimeMin = title.RuntimeMin ?? other.RuntimeMin,
            ImdbId = title.ImdbId ?? other.ImdbId,
            ImdbRating = ownImdbRating ? title.ImdbRating : other.ImdbRating,
            ImdbVotes = ownImdbRating ? title.ImdbVotes : other.ImdbVotes,
            TmdbVotes = title.TmdbVotes > 0 ? title.TmdbVotes : other.TmdbVotes,
            SeasonNames = title.SeasonNames is { Count: > 0 } ? title.SeasonNames : other.SeasonNames ?? title.SeasonNames,
            Facts = Fill(title.Facts, other.Facts),
            Cast = title.Cast is { Count: > 0 } ? title.Cast : other.Cast ?? title.Cast,
            Extras = Fill(title.Extras, other.Extras),
            From = title.From | other.From,
        };
    }

    private static TitleFacts? Fill(TitleFacts? facts, TitleFacts? other)
    {
        if (facts is null || other is null) return facts ?? other;

        return facts with
        {
            Genres = facts.Genres.Count > 0 ? facts.Genres : other.Genres,
            Cast = facts.Cast.Count > 0 ? facts.Cast : other.Cast,
            Directors = facts.Directors.Count > 0 ? facts.Directors : other.Directors,
            Language = facts.Language ?? other.Language,
            RuntimeMin = facts.RuntimeMin ?? other.RuntimeMin,
            EpisodeCount = facts.EpisodeCount ?? other.EpisodeCount,
            Keywords = facts.Keywords ?? other.Keywords,
            Writers = facts.Writers ?? other.Writers,
            Producers = facts.Producers is { Count: > 0 } ? facts.Producers : other.Producers ?? facts.Producers,
            Studios = facts.Studios ?? other.Studios,
            Countries = facts.Countries ?? other.Countries,
            AgeRating = facts.AgeRating ?? other.AgeRating,
            Collection = facts.Collection ?? other.Collection,
            Status = facts.Status ?? other.Status,
        };
    }

    private static TitleExtras? Fill(TitleExtras? extras, TitleExtras? other)
    {
        if (extras is null || other is null) return extras ?? other;

        return new TitleExtras
        {
            Tagline = extras.Tagline ?? other.Tagline,
            Released = extras.Released ?? other.Released,
            ShowType = extras.ShowType ?? other.ShowType,
            RottenTomatoes = extras.RottenTomatoes ?? other.RottenTomatoes,
            Metacritic = extras.Metacritic ?? other.Metacritic,
            Awards = extras.Awards ?? other.Awards,
            Budget = extras.Budget ?? other.Budget,
            BoxOffice = extras.BoxOffice ?? other.BoxOffice,
            TrailerUrl = extras.TrailerUrl ?? other.TrailerUrl,
            Website = extras.Website ?? other.Website,
        };
    }
}
