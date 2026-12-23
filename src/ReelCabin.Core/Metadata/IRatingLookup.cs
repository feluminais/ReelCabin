namespace ReelCabin.Core.Metadata;

/// <summary>
/// Source of IMDb ratings, keyed by IMDb id. Methods throw <see cref="MetadataUnavailableException"/> when the
/// source cannot answer (no key, key rejected, offline, over its limit). A title or season the source does not have a
/// rating for is <c>null</c> or absent, never an exception.
/// </summary>
public interface IRatingLookup
{
    // Some shows use continuous episode numbers across TMDB seasons and a single season in the pack.
    IReadOnlyDictionary<int, ImdbRating>? AbsoluteRatings(string showImdbId, SeasonDetails details) => null;

    /// <summary>
    /// The season rated by placing its episodes on IMDb's by title across the show. Null from a source that can't, or when
    /// no title matches.
    /// </summary>
    SeasonDetails? PlaceSeason(string showImdbId, SeasonDetails details) => null;

    /// <summary>The title's rating in the file loaded on this PC. Null from a source without one.</summary>
    ImdbRating? LocalTitle(string imdbId) => null;

    Task<ImdbRating?> GetTitleAsync(string imdbId, CancellationToken ct);

    /// <summary>The ratings of one season's episodes, by episode number. An episode with no rating is left out.</summary>
    Task<IReadOnlyDictionary<int, ImdbRating>> GetSeasonAsync(string showImdbId, int season, CancellationToken ct);

    /// <summary>
    /// The season's ratings as OMDb's API has them, whatever <see cref="GetSeasonAsync"/> answers from. Null from a
    /// source that does not ask OMDb, or has no key for it.
    /// </summary>
    Task<IReadOnlyDictionary<int, ImdbRating>?> GetOmdbSeasonAsync(string showImdbId, int season, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<int, ImdbRating>?>(null);

    /// <summary>
    /// IMDb's episodes of one season with their titles and air dates, as OMDb's API lists them. Null from a source that
    /// does not ask OMDb, or has no key for it. <see cref="ImdbNumbering"/> places TMDB's episodes on them.
    /// </summary>
    Task<IReadOnlyList<ImdbListedEpisode>?> GetEpisodeListAsync(string showImdbId, int season, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ImdbListedEpisode>?>(null);
}
