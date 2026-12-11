using System.Globalization;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata;

/// <summary>Addresses of a title's pages on the sites the ratings come from.</summary>
public static class ProviderLinks
{
    public static string Name(RatingSource source) => source == RatingSource.Imdb ? "IMDb" : "TMDB";

    /// <summary>The title's own page. Null when it has none there (a title read from OMDb has none on TMDB) or its IMDb id is not known.</summary>
    /// <param name="id">The title's id, as <see cref="EpisodeList"/> takes a show's.</param>
    public static string? Title(RatingSource source, TitleKind kind, int id, string? imdbId)
    {
        if (source == RatingSource.Tmdb)
            return id > 0 ? string.Create(CultureInfo.InvariantCulture, $"https://www.themoviedb.org/{(kind == TitleKind.Movie ? "movie" : "tv")}/{id}") : null;

        return ImdbIdOf(id, imdbId) is { } known ? $"https://www.imdb.com/title/{known}/" : null;
    }

    /// <summary>
    /// The page listing one season's episodes with their ratings. Null when the show has no page there (a show read
    /// from OMDb has none on TMDB) or its IMDb id is not known.
    /// </summary>
    /// <param name="showId">The show's id: TMDB's, or below zero for a show found through OMDb (see <see cref="ImdbKeys"/>).</param>
    public static string? EpisodeList(RatingSource source, int showId, string? showImdbId, int season)
    {
        if (source == RatingSource.Tmdb)
            return showId > 0 ? string.Create(CultureInfo.InvariantCulture, $"https://www.themoviedb.org/tv/{showId}/season/{season}") : null;

        return ImdbIdOf(showId, showImdbId) is { } imdbId
            ? string.Create(CultureInfo.InvariantCulture, $"https://www.imdb.com/title/{imdbId}/episodes?season={season}")
            : null;
    }

    private static string? ImdbIdOf(int id, string? imdbId)
    {
        var known = ImdbKeys.IsImdbKey(id) ? ImdbKeys.ToImdb(id) : imdbId;
        return IsImdbId(known) ? known : null;
    }

    // "tt" and digits: the id goes into an address as it is.
    private static bool IsImdbId(string? id) =>
        id is { Length: > 2 } && id.StartsWith("tt", StringComparison.Ordinal) && id.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;
}
