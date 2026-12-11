using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Sends each question to the source that can answer it. Searches go to TMDB while it has a key and to OMDb when only
/// OMDb has one. With neither key nothing is asked, and the failure names no service, since a key for either would do.
/// A title or a season is read through <see cref="TitleAssembler"/>. A title TMDB finds that the app already holds
/// under its IMDb key comes back under that key, so it is the same title everywhere.
/// </summary>
public sealed class MetadataSources(
    IMetadataProvider tmdb, IMetadataProvider omdb, Func<bool> hasTmdbKey, Func<bool> hasOmdbKey, TitleAssembler titles, TitleIdStore ids)
    : IMetadataProvider
{
    private IMetadataProvider Finder => hasTmdbKey() ? tmdb
        : hasOmdbKey() ? omdb
        : throw new MetadataUnavailableException(UnavailableReason.NoKey, "No TMDB or OMDb key is set.");

    public async Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
        Keyed(await Finder.SearchAsync(title, year, kind, ct).ConfigureAwait(false), ids.Linked());

    public async Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
        Keyed(await Finder.SearchAnyAsync(query, ct).ConfigureAwait(false), ids.Linked());

    public async Task<SearchEverything> SearchEverythingAsync(string query, CancellationToken ct)
    {
        var found = await Finder.SearchEverythingAsync(query, ct).ConfigureAwait(false);
        return found with { Titles = Keyed(found.Titles, ids.Linked()) };
    }

    public Task<IReadOnlyList<GenreCandidate>> GetGenresAsync(CancellationToken ct) =>
        hasTmdbKey() ? tmdb.GetGenresAsync(ct) : Task.FromResult<IReadOnlyList<GenreCandidate>>([]);

    public async Task<IReadOnlyList<SearchCandidate>> DiscoverAsync(
        TitleKind kind, TitleFilter filter, int? personId, bool acting, bool directing, CancellationToken ct)
    {
        if (!hasTmdbKey())
            throw new MetadataUnavailableException(UnavailableReason.NoKey, "No TMDB key is set.", service: ApiService.Tmdb);

        return Keyed(await tmdb.DiscoverAsync(kind, filter, personId, acting, directing, ct).ConfigureAwait(false), ids.Linked());
    }

    /// <summary>A person OMDb named has no credits to look up: OMDb knows people only by name.</summary>
    public async Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct)
    {
        if (personId < 0) return new PersonCredits([], []);

        var credits = await tmdb.GetPersonCreditsAsync(personId, ct).ConfigureAwait(false);
        var linked = ids.Linked();
        return new PersonCredits(Keyed(credits.Acting, linked), Keyed(credits.Directing, linked));
    }

    /// <summary>Null for a person OMDb named.</summary>
    public Task<PersonDetails?> GetPersonAsync(int personId, CancellationToken ct) =>
        personId < 0 ? Task.FromResult<PersonDetails?>(null) : tmdb.GetPersonAsync(personId, ct);

    public async Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
        await Finder.FindByImdbIdAsync(imdbId, ct).ConfigureAwait(false) is { } found
            ? (ids.Linked().GetValueOrDefault(found, found.TmdbId), found.Kind)
            : null;

    public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => titles.GetTitleAsync(tmdbId, kind, ct);

    public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) => titles.GetSeasonAsync(showTmdbId, season, ct);

    public Task<string?> GetEpisodeOverviewAsync(string episodeImdbId, CancellationToken ct) => omdb.GetEpisodeOverviewAsync(episodeImdbId, ct);

    private static IReadOnlyList<SearchCandidate> Keyed(
        IReadOnlyList<SearchCandidate> found, IReadOnlyDictionary<(int TmdbId, TitleKind Kind), int> linked) =>
        linked.Count == 0
            ? found
            : found.Select(c => linked.TryGetValue((c.TmdbId, c.Kind), out var key) ? c with { TmdbId = key } : c).ToList();
}
