namespace ReelCabin.Core.Metadata.Imdb;

/// <summary>
/// Where IMDb ratings come from: the file loaded on this PC first, which costs nothing, then OMDb for what the file
/// has no rating for, while an OMDb key is set. A season the file knows any episode of is answered from the file alone;
/// <see cref="GetOmdbSeasonAsync"/> asks OMDb for that season all the same.
/// </summary>
public sealed class ImdbRatings(ImdbDataset data, IRatingLookup omdb, Func<bool> hasOmdbKey) : IRatingLookup
{
    public IReadOnlyDictionary<int, ImdbRating>? AbsoluteRatings(string showImdbId, SeasonDetails details) =>
        data.AbsoluteRatings(showImdbId, details);

    public SeasonDetails? PlaceSeason(string showImdbId, SeasonDetails details) => data.Rate(showImdbId, details);

    public ImdbRating? LocalTitle(string imdbId) => data.Title(imdbId);

    public async Task<ImdbRating?> GetTitleAsync(string imdbId, CancellationToken ct)
    {
        if (LocalTitle(imdbId) is { } local) return local;

        return hasOmdbKey() ? await omdb.GetTitleAsync(imdbId, ct).ConfigureAwait(false) : null;
    }

    public async Task<IReadOnlyDictionary<int, ImdbRating>> GetSeasonAsync(string showImdbId, int season, CancellationToken ct)
    {
        var local = data.Season(showImdbId, season);
        if (local.Count > 0 || !hasOmdbKey()) return local;

        return await omdb.GetSeasonAsync(showImdbId, season, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<int, ImdbRating>?> GetOmdbSeasonAsync(string showImdbId, int season, CancellationToken ct) =>
        hasOmdbKey() ? await omdb.GetSeasonAsync(showImdbId, season, ct).ConfigureAwait(false) : null;

    public async Task<IReadOnlyList<ImdbListedEpisode>?> GetEpisodeListAsync(string showImdbId, int season, CancellationToken ct) =>
        hasOmdbKey() ? await omdb.GetEpisodeListAsync(showImdbId, season, ct).ConfigureAwait(false) : null;
}
